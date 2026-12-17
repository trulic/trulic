---
name: catch-up
description: Resume an old Trulic task when the user says "catch up", "catch me up", or asks to pick up this thread. Refresh work that still matters and retire obsolete work. For a status-only request, report without changes.
---

# Catch up

Give the user one next step or clear the thread when its purpose is complete.

A plain catch-up request authorizes a rebase and leased push of this thread's own PR branch, closure of its obsolete PRs and issues, a handoff comment, cleanup of its resources and settlement of this thread. Respect narrower requests. For status only, inspect and report without mutations. Never merge, take over another thread's work or start the next item on a catch-up alone.

## Recover the goal

- Read the request, later decisions and last handoff. Identify the behavior a Trulic author expects and the evidence that would prove it. Keep prior scope and review decisions.
- Match the thread to the worktree, branch, commits and linked PRs. Check staged, unstaged, untracked and unpushed work. The same GitHub author can have several threads. Require evidence of ownership before any change.
- Fetch origin and check live GitHub. For status only, read remote tips without a fetch. Compare current main with the original reproduction, acceptance criteria or relevant code. Check each PR's actual base separately, especially in a stack. A closed PR alone proves little.
- Read the issue and all comments. Check [work already underway](../../../docs/agents/issue-tracker.md#work-already-underway), including ancestors and competing PRs. For a plan, check the umbrella's “Done means” criteria and [work order](../../../docs/agents/issue-tracker.md#work-order). Identify the first unfinished child and any open prerequisite or Decision.
- For an adoption wave, recover the rule, the last probe result and the Trulic gap it exposed. A host workaround can hide an open defect.

**Retire** only if the whole goal is satisfied, obsolete or clearly covered by a more complete replacement. Check for unique work first. **Continue** if any part remains or evidence is uncertain. If ownership, remote state or scope is unclear, leave the affected work untouched and say what needs confirmation.

## Continue

1. Compare changes on the base since divergence with the intent of the patch. Check the relevant glossary terms, ADRs and tests for changed assumptions. If the design no longer fits, describe the smallest rewrite and stop before a push.
2. Follow [ship-plan](../ship-plan/SKILL.md) for branch refresh. Rebase automatically for conflicts or overlapping changes. Leave unrelated base advances alone. Use the actual PR base, or the intended local base before a PR exists. Preserve stack boundaries. With no PR, keep the refresh local.
3. Record the old tip, fork point and remote head SHA first. Require the local PR tip to match the recorded remote head. Never publish local-only edits. For a dirty checkout, rebase the recorded tip in a disposable detached worktree. Leave the original files and branch intact. If that checkout has no PR, defer the refresh. Abort your rebase if conflict resolution requires a design choice.
4. Compare the old and new patch series with `git range-diff`. Run [focused checks](../../../docs/agents/testing.md#running-tests-and-benchmarks) for the affected behavior. Confirm the exit code and that the intended tests ran. On an unexplained difference or failed check, preserve the original tip and report the blocker.
5. Push a verified refresh only to the owned PR head with `--force-with-lease=refs/heads/<branch>:<recorded-sha>`. Stop on lease failure. Remove your disposable worktree once its result is safe and the tree is clean. Flag any local branch left at the old tip.
6. Even when no refresh was necessary, read checks and reviews on the current PR head. Confirm failures on that head before consulting logs. Identify which review findings still apply.

Leave the thread open. Give a 15-second briefing in plain English. Lead with the behavior and why it matters. Link the issue or PR, state what changed and give current CI and review status. List up to three remaining items. End with one concrete action or one decision with a recommendation. Omit empty sections and commit history.

## Retire

1. Recheck the live heads and outstanding scope. Close only this thread's redundant open PRs and obsolete issues it created. Give the reason and link the evidence. Keep shared issues and issues that await a replacement PR open. Preserve any umbrella with unmet criteria.
2. When another open PR takes over, link the closed PR in one comment on the replacement. Mention any useful evidence and ask its author to flag a change of plan. Check for an existing handoff before posting.
3. Stop only resources this thread started. Verify recorded handles and process command lines. Remove only disposable worktrees you created and verified clean. Preserve user edits, shared resources and unique commits. In T3 Code, unwatch this thread's retired PRs.
4. If any action fails or work could be lost, leave the thread open and report what remains. Otherwise, in T3 Code, call `t3_thread_organize` with `settle` for this thread as the last tool call. Give a brief receipt with the reason, links and any resources left intact.
