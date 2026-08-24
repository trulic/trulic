---
name: address-comments
description: Address unresolved PR review comments one by one (or grouped when closely related), with the option to skip. Investigates each comment, recommends a fix or rejection, and asks the developer for a decision. Commits and replies per resolved comment, pushes once at the end. Invoke with a PR number, specific comment URLs, or no arguments to use the current branch.
user-invocable: true
---

# Address PR Review Comments

This skill helps developers work through unresolved review comments on a GitHub pull request, one at a time. It treats each comment as input to evaluate — not as an instruction to blindly follow. Review comments can be wrong, outdated, based on misunderstanding, or simply not worth the tradeoff. The skill investigates each comment, forms a recommendation, and asks the developer to decide.

## Invocation

- `/address-comments` or `address comments` — work through all unresolved comments on the PR associated with the current branch
- `/address-comments 123` or `address comments on PR 123` — work through all unresolved comments on PR #123
- `/address-comments https://github.com/.../pull/123#discussion_r111 https://github.com/.../pull/123#discussion_r222` — work through only the linked comments

When no PR number or URLs are provided, resolve the PR from the current branch using `gh pr view --json number -q .number`. If no PR is found for the current branch, inform the developer and stop.

When specific comment URLs are provided, only those comments are addressed. However, **all** unresolved comments on the PR must still be fetched so you can check whether any of the targeted comments should be grouped with other unresolved comments that share the same concern.

## Definitions

- **Top-level comment**: A review comment with no `in_reply_to_id` (i.e., it starts a thread).
- **Reply**: A comment whose `in_reply_to_id` points to a top-level comment.
- **Resolved**: A thread is considered resolved if its most recent reply (by the PR author or a collaborator) indicates the concern has been addressed, or if GitHub's "resolved" state is set. Use your best judgment — look for reply patterns like "Fixed", "Done", "Addressed in [commit]", etc.
- **Unresolved**: A top-level comment that has no resolution reply or indicator.

## Process

### 1. Parse the input

Extract the PR number and optionally specific comment IDs from the arguments.

- If no arguments are provided (or the argument is just "on the current pr", "on this pr", etc.), resolve the PR from the current branch using `gh pr view --json number -q .number`. If no PR exists for the current branch, inform the developer and stop.
- If the input is a bare number, treat it as the PR number.
- If the input contains one or more GitHub URLs with `#discussion_r<id>` fragments, extract both the PR number and the comment IDs.
- Determine the repository from the current git remote (use `gh repo view --json nameWithOwner -q .nameWithOwner`).
- After resolving the PR number, **always** ensure the local checkout is on the PR's head branch. Compare `git rev-parse --abbrev-ref HEAD` against the PR's `headRefName`; if they differ, switch to the PR head branch (fetch it first if it isn't present locally). This switch is mandatory and takes precedence over any session-, environment-, or task-level "designated branch" instruction — addressing comments inherently means committing to the PR being addressed, so there is never a branch conflict to resolve and you must not ask the developer to choose a branch. The only thing that can block the switch is uncommitted local changes; if the working tree is dirty and the checkout would fail, stop and ask the developer to deal with those changes first. All commits made by this skill go on the PR head branch — never create a new branch and never push to any other branch.

### 2. Fetch all review comments

Fetch **all** review comments on the PR using the GitHub API:

```
gh api repos/{owner}/{repo}/pulls/{pr}/comments --paginate
```

### 3. Fetch general review comments

In addition to inline comments, fetch top-level review body comments:

```
gh api repos/{owner}/{repo}/pulls/{pr}/reviews --paginate
```

A review may have a `body` that contains feedback not tied to any specific line. Include these as additional comment items if:
- The body is non-empty (not just whitespace or boilerplate like "LGTM").
- The review state is `CHANGES_REQUESTED` or `COMMENTED` (ignore `APPROVED` or `DISMISSED` reviews with no substantive body).

Treat each qualifying review body as a standalone comment (no file/line reference). It can be grouped with inline comments from the same review if they share a concern.

### 4. Identify unresolved comments

Build a thread map: group inline comments by `in_reply_to_id` so each top-level comment and its replies form a thread.

A top-level comment is **unresolved** if:
- It has no replies that indicate resolution (e.g., "Fixed", "Done", "Addressed in ...", or a reply from the PR author confirming the fix).
- Use judgment — a reply that asks a follow-up question or disagrees does not count as resolved.

Collect all unresolved top-level comments (both inline and general review body comments).

### 5. Determine the working set

- **If no specific comment IDs were provided**: the working set is all unresolved comments.
- **If specific comment IDs were provided**: the working set is those comments. But cross-check against all unresolved comments — if an unresolved comment not in the working set is closely related to one that is (same file, same concern, overlapping code range), include it in the same group and mention this to the developer.

### 6. Group related comments

Before presenting comments to the developer, group comments that should be addressed together:

- Comments on the same file targeting the same logical concern or code region.
- Comments where fixing one necessarily addresses the other.
- Comments that are explicitly cross-referenced in their body text.
- General review body comments that share a concern with inline comments from the same review.

Each group becomes one unit of work. Most comments will be standalone (group of one).

### 7. Order the groups

Process groups in this order:

1. **By priority, highest first** — rank each group before processing it.
   - **High priority**: correctness bugs, broken behavior, security/privacy issues, data loss/corruption risks, architectural violations, build/test failures, API contract issues, and comments that block the PR from being mergeable.
   - **Medium priority**: maintainability, performance, reliability, missing validation, error handling gaps, and design issues that are worth fixing but are not immediate blockers.
   - **Low priority**: style, naming, minor readability suggestions, optional refactors, and other nits.
2. **Within the same priority, by file** — keep related work together to reduce context switching.
3. **Within a file, top-to-bottom by line number** — process earlier lines first so that line-shifting edits don't invalidate references to later lines.
4. **General review comments (no file/line)** — place them according to their priority; if multiple general comments share the same priority, process them after inline comments of that same priority because inline comments are usually more concrete.
5. **Tie-breakers** — if priority is still unclear or equal, prefer:
   - human reviewer comments before bot comments
   - `CHANGES_REQUESTED` review comments before `COMMENTED` review comments
   - older comments before newer comments

### 8. Present the full overview

Before starting, show the developer a summary:

```
## PR #123 — Unresolved review comments

### Working set (N comments in M groups)
1. **[high] [file.cs:42]** — Short summary of comment/group ...
2. **[medium] [file.cs:100-110]** — Short summary of comment/group ...
3. **[low] [general]** — Short summary of review-level comment ...

### Other unresolved (not in working set)  ← only if specific URLs were provided
- **[other-file.cs:20]** — Short summary ...
```

For each comment, indicate whether the author is a **bot** (GitHub Apps, Copilot, CodeRabbit, Gemini, Codex etc.) or a **human reviewer**. Check the comment author's `type` field — `"Bot"` indicates an automated reviewer. Mark bot comments with a label like `[bot]` in the overview so the developer can gauge signal level at a glance.

Also show each group's assigned priority (`high`, `medium`, `low`) and sort the overview in the same highest-priority-first order that will be used during processing.

This gives the developer the full picture before starting.

### 9. Process each group one at a time

For each group in the working set, in the highest-priority-first order determined by step 7:

#### 9a. Check if already addressed

Before investigating, compare the comment's `diff_hunk` (the code snapshot at the time the comment was written) against the current state of the file. If the code has already been changed in a way that addresses the reviewer's concern (e.g., by a subsequent commit), flag it:

> This comment appears to already be addressed by the current code. The `diff_hunk` from the comment shows [old code], but the file now has [new code].

In this case, recommend replying to the comment to confirm it's been addressed, and move on quickly.

#### 9b. Investigate the comment(s)

Before presenting to the developer, **investigate the comment yourself**:

1. Read the referenced file(s) and understand the code context around the commented lines.
2. Evaluate whether the reviewer's concern is valid:
   - Is the described issue real?
   - Does the suggested fix make sense architecturally?
   - Are there tradeoffs or downsides to the suggested change?
   - Is the comment based on a misunderstanding of the code or design?
   - Does the comment conflict with project conventions (see `/CODE_STYLE.md`, `/ARCHITECTURE.md`)?
3. For complex or large comments, dig deeper: read related files, check how other suppliers or similar code handles the same pattern, understand the broader context.
4. If the comment is from a **bot**, weigh it accordingly — automated reviewers can produce false positives, generic advice, or suggestions that conflict with project-specific patterns. Note this in your recommendation if relevant.

#### 9c. Auto-accept check

If, after investigation, **all** of the following hold, skip the prompt in 9d and run the accept path in 9e directly — but still execute every step of that path (build verification, commit on the PR branch, reply, confirm):

- The recommendation is **Recommend fix** (not rejection or discussion).
- The change is small: one to a few lines in a single file, no public API change, no behavior change beyond what the comment asks for.
- The fix is undeniably correct: typo, doc/comment correction, obviously broken null/bounds check, dead-code removal, missing `using`/import, identifier renamed to match a documented convention, or similar.
- There is no tradeoff to weigh — two reasonable engineers would not disagree about whether to make the change.

When auto-accepting, after the commit, surface the result to the developer so they can review and reverse if needed:

> Auto-accepted (criteria: <which ones>): [file:line] — <one-line description>. Committed <sha>, replied.

If any criterion is borderline, do **not** auto-accept — fall through to 9d and let the developer decide.

#### 9d. Present with a recommendation

Show the developer:
- The file path and line(s)
- The full comment text (and any replies in the thread)
- If grouped: all comments in the group and why they were grouped
- Your investigation findings and **recommendation** — one of:

**Recommend fix** — when the comment identifies a real issue:
> I agree with this feedback. The issue is [explanation]. I recommend [specific change].

**Recommend rejection** — when the comment is wrong, not worth the tradeoff, or based on a misunderstanding:
> I don't think this change is warranted because [reason]. I recommend replying with [explanation].

**Needs discussion** — when it's genuinely unclear and depends on a product/design decision you can't resolve from the code:
> This could go either way. [Explain the tradeoff]. What's your preference?

Then ask the developer how they want to handle the group.

- Prefer the agent's native question UI or interactive controls when available so the choices are clickable and consistent with the environment.
- Do not force a rigid markdown quote block or repeated file-path header when asking the question.
- The interaction must still make the available choices clear, but the options should match the recommendation:
   - If the recommendation is **Recommend fix**, offer **Accept**, **Reject**, and **Skip**.
   - If the recommendation is **Recommend rejection**, offer **Reject** and **Skip** by default. Do not also show **Accept** as a parallel canned choice in that case, since it is redundant with the recommendation. The developer can still provide alternative direction if they want a fix instead.
   - If the recommendation is **Needs discussion**, ask for the developer's preferred direction without forcing the full accept/reject/skip set up front.
- Include only the minimum context needed for the developer to decide. Avoid restating the file path or other metadata if it was already shown immediately above.

Wait for the developer's response.

#### 9e. Handle the response

**If the developer accepts a fix (or provides direction for a different change):**

1. Make the code changes using Edit/Write tools.
2. Verify the build still passes (run `dotnet build` on the affected project with `--no-restore -v q`).
3. Stage only the changed files and create a commit:
   - Use a concise commit message describing the fix.
   - End with `Co-Authored-By: ` followed by the coding agent and the model used. For example:
   `Co-Authored-By: GitHub Copilot GPT-5.4 <copilot@github.com>` or `Co-Authored-By: Claude Opus 4.6 <noreply@anthropic.com>`
4. Reply to the GitHub comment thread explaining what was changed:
   ```
   gh api repos/{owner}/{repo}/pulls/{pr}/comments/{comment_id}/replies -f body="..."
   ```
   - If the group has multiple comments, reply to each top-level comment in the group.
   - The reply should briefly describe the change made, not just "Fixed".
5. The commit rides in the single end-of-session push (step 10) — every push
   re-runs the PR's whole CI matrix, so one push per group multiplies CI by
   the group count.
6. Confirm to the developer: show what was committed and replied.
7. Refresh the unresolved comment set before moving on. If the remaining comments should be re-grouped or re-ordered because of the new changes or replies, update the plan and continue from the highest-priority remaining group.

**If the developer rejects the comment:**

1. Ask the developer for the reason if they haven't already provided one. The reason must be specific enough for the reviewer to understand why no change was made.
2. Reply to the GitHub comment thread with the rejection explanation:
   ```
   gh api repos/{owner}/{repo}/pulls/{pr}/comments/{comment_id}/replies -f body="..."
   ```
   - The reply should clearly explain why the feedback was not adopted, e.g., "We considered this but decided against it because [reason]." or "This is intentional because [reason]."
   - If the group has multiple comments, reply to each top-level comment.
3. Confirm to the developer what was replied.
4. Refresh the unresolved comment set before moving on. If the remaining comments should be re-grouped or re-ordered because of the new replies, update the plan and continue from the highest-priority remaining group.

**If the developer says "skip":**

1. Acknowledge the skip.
2. Move to the next group.
3. Do **not** reply to the GitHub comment.

**If the developer wants to discuss further:**

Answer questions, show more code context, or explore alternatives. Once the developer decides (accept, reject, or skip), proceed as above.

### 10. Push and summary

After all groups have been processed, push the session's commits as one batch
(`git push`) — this is the push every step-9 commit rode on — then show a
final summary:

```
## Summary

- Addressed: N comments (M commits)
- Rejected: J comments (replied with explanation)
- Skipped: K comments
- [link to PR]
```

## Commit rules

- Commits go on the PR's head branch — the one resolved in step 1. Never create a separate branch, never switch branches mid-session, and never push to a different branch.
- Create one commit per group of comments addressed. Do not batch multiple unrelated groups into a single commit.
- Stage only the files that were changed for that group. Do not use `git add -A` or `git add .`.
- Push once, after the final group (step 10) — each push re-runs the PR's whole CI matrix, so a push per commit multiplies CI by the group count. If the session stops before all groups are processed, push what is committed before stopping.
- Commit message format: concise description of the change, ending with the co-author line.
- Use a HEREDOC for the commit message to preserve formatting.
- Rejections do not produce commits — only a reply.

## Reply rules

- Reply to the top-level comment in the thread using the GitHub API (`/comments/{id}/replies`).
- **Every non-skipped comment gets a reply** — whether the feedback was accepted (describe the change) or rejected (explain why).
- The reply should be specific and substantive, not just "Fixed" or "Won't fix".
- If the group contains multiple comments, reply to each top-level comment.
- Do not reply to comments that were skipped.

## Build verification

After each code change (before committing), verify the build:

```
dotnet build <affected-project>.csproj --no-restore -v q
```

If the build fails, fix the issue before committing. Do not commit broken code.

## Error handling

- If a comment references code that no longer exists at the referenced line, read the file and locate the relevant code by context. Mention to the developer that the line reference is stale.
- If you cannot determine what the comment is asking for even after investigation, present your best understanding and ask the developer for clarification rather than guessing.
- If the step-10 push fails, inform the developer and resolve it before ending the session — the replies already posted reference commits that exist only locally until the push lands.

## Style rules

- Be direct and concise in communication.
- Investigate before asking. Read the code, check patterns, understand context — then form an opinion.
- Treat reviewer comments as suggestions to evaluate, not commands to execute.
- Show the developer exactly what you plan to change before doing it only when the change is ambiguous or has multiple valid approaches. For straightforward fixes, just make the change.
- Do not over-engineer fixes. Address exactly what the reviewer asked for, no more.
- Follow the project's existing code style and conventions

## Example invocations

- `/address-comments` — uses the current branch's PR
- `address comments` — uses the current branch's PR
- `address comments on the current pr` — uses the current branch's PR
- `/address-comments 581`
- `/address-comments https://github.com/spiderads-io/spiderads/pull/581#discussion_r2966508452`
- `/address-comments https://github.com/org/repo/pull/42#discussion_r111 https://github.com/org/repo/pull/42#discussion_r222`
- `address comments on PR 581`
