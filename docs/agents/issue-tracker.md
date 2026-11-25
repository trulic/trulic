# Issue tracker: GitHub

Issues and specs for this repo live as GitHub issues in `trulic/trulic`. Use the `gh` CLI for all operations — it infers the repo from `git remote -v` automatically when run inside a clone.

## Conventions

- **Create an issue**: `gh issue create --title "..." --body "..."`. Use a heredoc for multi-line bodies.
- **Read an issue**: `gh issue view <number> --json number,title,body,labels,comments`. Read the comments, all of them: a comment can supersede the body (#896 says so in its own first line). `gh issue view --comments` prints a Projects (classic) deprecation error and nothing else. The type is not a `gh issue view` field; read it with `gh api repos/trulic/trulic/issues/<number> --jq .type.name`.
- **List issues**: `gh issue list --state open --json number,title,body,labels,comments --jq '[.[] | {number, title, body, labels: [.labels[].name], comments: [.comments[].body]}]'` with appropriate `--label` and `--state` filters.
- **Comment on an issue**: `gh issue comment <number> --body "..."`
- **Apply / remove labels**: `gh issue edit <number> --add-label "..."` / `--remove-label "..."`
- **Close**: `gh issue close <number> --comment "..."`

## Issue status

GitHub's native issue status shows where implementation stands. Set **In progress** when a builder starts the work, even before a draft PR exists. **In progress** and **In review** are in the `started` category. See [Ship-plan intake](../../.agents/skills/ship-plan/SKILL.md#check-for-work-in-progress) for how the skill handles issues already underway. [Native issue API](https://docs.github.com/en/rest/issues/issues#update-an-issue)

```sh
gh api -H 'X-GitHub-Api-Version: 2026-03-10' repos/trulic/trulic/issues/<number> --jq '{state, status: .status.name}'
gh api --method PATCH -H 'X-GitHub-Api-Version: 2026-03-10' repos/trulic/trulic/issues/<number> -f 'status=In progress' --jq '{state, status: .status.name}'
```

Read immediately before the update. Apply it only to an open issue with no status, **Backlog**, or **Todo**. Check that the response shows **In progress**. If the preview or write permission is unavailable, report the missed update and continue the build.

GitHub moves issues linked to a draft PR to **In review** when the PR becomes ready for review. It sets **Done** when an issue closes as completed. Let those events drive the later statuses. Closing keywords create links only for PRs that target the default branch. [GitHub issue status preview](https://github.blog/changelog/2026-11-23-issue-statuses-and-repository-boards-are-in-public-preview/) · [Linking a pull request](https://docs.github.com/en/issues/tracking-your-work-with-issues/using-issues/linking-a-pull-request-to-an-issue)

A pause or handoff keeps the issue in progress. If the work is abandoned, the owner can return the issue to **Todo** or **Backlog**.

### Work already underway

Treat an open issue as underway when its native status is **In progress** or **In review**, or when an open PR implements it. A started status on an umbrella covers its descendants. An open PR that implements an ancestor issue also covers its descendants.

A GitHub closing reference or a link in the PR sidebar identifies work on an issue. For other references in the PR title, body, or branch name, check what the PR implements. A PR for a child can cite the umbrella for context.

## Issue types

Every issue gets a GitHub **issue type** — `Bug`, `Feature`, `Task`, `Decision`, or `Umbrella` — set on the issue's type field, not as a label. The type carries the *kind*; triage labels carry only *workflow state* (see [`triage-labels.md`](triage-labels.md)); the remaining labels carry orthogonal axes (`area: *`, `large`, `deferred`/`post-1.0`, `breaking-change`). Priority is an issue field, not a label (see [`triage-labels.md`](triage-labels.md#priority)).

Use `Decision` when the blocker is a call only a human can make, and re-type it to `Bug`/`Feature`/`Task` once decided. A `Decision` issue with one section per question, such as the one a [ship-plan handoff](../../.agents/skills/ship-plan/SKILL.md#file-what-does-not-ship) files, keeps its type: put each answer's work in its own issue or an existing group, link it from the section, and close the `Decision` issue when every section has an answer.

### Umbrella issues

An `Umbrella` is the parent of a set of GitHub sub-issues. The children carry their own types, `Decision` included. The umbrella's body holds what no child can: the cause the children share, the build order and the reason for it, the dependencies on issues outside the set, and a "Done means" section that states when the umbrella closes. "Done means" can ask for more than the children (#911 asks for a test that keeps a fifth comparison site from being added), so an umbrella closes when that section holds, not when its last child does. An umbrella can be the child of another umbrella (#19 lists #911 as a prerequisite).

- **List the children**: `gh api repos/trulic/trulic/issues/<number>/sub_issues --jq '.[] | "#\(.number) \(.type.name) \(.state) \(.title)"'`.
- **Find the parent**: `gh api graphql -f query='{ repository(owner:"trulic", name:"trulic") { issue(number:<number>) { parent { number title } } } }'`.
- **Progress**: `gh api repos/trulic/trulic/issues/<number> --jq .sub_issues_summary`.
- **Add a child**: `gh api --method POST repos/trulic/trulic/issues/<parent>/sub_issues -F sub_issue_id=<child-db-id>`, where the id is the child's database id (`gh api repos/trulic/trulic/issues/<child> --jq .id`), the same id form the dependency endpoint below takes.
- **Reorder a child**: `gh api --method PATCH repos/trulic/trulic/issues/<parent>/sub_issues/priority -F sub_issue_id=<child-db-id> -F after_id=<sibling-db-id>` (or `-F before_id=<sibling-db-id>`). Both ids are database ids.

## Work order

Four tools hold the data that the order of work comes from. Each one answers one question. Do not use one tool to answer another tool's question. The [`whats-next`](../../.agents/skills/whats-next/SKILL.md) skill computes the order from this data, and it holds every ranking rule. Do not write an order of work anywhere else: not in a milestone description, and not in an issue comment.

| Question | Tool | Where it is written |
| --- | --- | --- |
| Which release needs it? | Milestone | Membership. The description states the scope and the rule for membership, never an order. |
| In which order inside a cause group? | Sub-issue order | The umbrella's sub-issue list. It matches the build order in the umbrella body, which gives the reason. |
| What must be done first? | Native "blocked by" dependency | The child issue. Use it for a hard prerequisite only, usually a `Decision` that gates an implementation. A preferred order is sub-issue order, not a dependency. |
| How much does it matter? | Priority field | See [`triage-labels.md`](triage-labels.md#priority). |

Add a dependency with the command under "Blocking" in [Wayfinding operations](#wayfinding-operations). When you change an umbrella's build order in its body, reorder its sub-issues in the same session, so the list and the body agree.

**The next issue to take.** Run the `whats-next` skill. To change what it picks, change the data in the table above: move an issue to another milestone, set its Priority, add a "blocked by" link, or reorder an umbrella's sub-issues.

## Pull requests as a triage surface

**PRs as a request surface: no.** _(Set to `yes` if this repo treats external PRs as feature requests; `/triage` reads this flag.)_

When set to `yes`, PRs run through the same labels and states as issues, using the `gh pr` equivalents:

- **Read a PR**: `gh pr view <number> --comments` and `gh pr diff <number>` for the diff.
- **List external PRs for triage**: `gh pr list --state open --json number,title,body,labels,author,authorAssociation,comments` then keep only `authorAssociation` of `CONTRIBUTOR`, `FIRST_TIME_CONTRIBUTOR`, or `NONE` (drop `OWNER`/`MEMBER`/`COLLABORATOR`).
- **Comment / label / close**: `gh pr comment`, `gh pr edit --add-label`/`--remove-label`, `gh pr close`.

GitHub shares one number space across issues and PRs, so a bare `#42` may be either — resolve with `gh pr view 42` and fall back to `gh issue view 42`.

## When a skill says "publish to the issue tracker"

Create a GitHub issue.

## When a skill says "fetch the relevant ticket"

Run `gh issue view <number> --json number,title,body,labels,comments` and read every comment (see "Read an issue" above).

## Wayfinding operations

Used by `/wayfinder`. The **map** is a single issue with **child** issues as tickets.

- **Map**: a single issue labelled `wayfinder:map`, holding the Notes / Decisions-so-far / Fog body. `gh issue create --label wayfinder:map`.
- **Child ticket**: an issue linked to the map as a GitHub sub-issue (`gh api` on the sub-issues endpoint). Where sub-issues aren't enabled, add the child to a task list in the map body and put `Part of #<map>` at the top of the child body. Labels: `wayfinder:<type>` (`research`/`prototype`/`grilling`/`task`). Once claimed, the ticket is assigned to the driving dev.
- **Blocking**: GitHub's **native issue dependencies** — the canonical, UI-visible representation. Add an edge with `gh api --method POST repos/trulic/trulic/issues/<child>/dependencies/blocked_by -F issue_id=<blocker-db-id>`, where `<blocker-db-id>` is the blocker's numeric **database id** (`gh api repos/trulic/trulic/issues/<n> --jq .id`, _not_ the `#number` or `node_id`). GitHub reports `issue_dependencies_summary.blocked_by` (open blockers only — the live gate). Where dependencies aren't available, fall back to a `Blocked by: #<n>, #<n>` line at the top of the child body. A ticket is unblocked when every blocker is closed.
- **Frontier query**: list the map's open children (`gh issue list --state open`, scoped to the map's sub-issues / task list), drop any with an open blocker (`issue_dependencies_summary.blocked_by > 0`, or an open issue in the `Blocked by` line) or an assignee; first in map order wins.
- **Claim**: `gh issue edit <n> --add-assignee @me` — the session's first write.
- **Resolve**: `gh issue comment <n> --body "<answer>"`, then `gh issue close <n>`, then append a context pointer (gist + link) to the map's Decisions-so-far.

**Labels not yet created.** None of the `wayfinder:*` labels exist on this repo, so the commands above fail until they do. Create them before the first `/wayfinder` session:

```
gh label create wayfinder:map       --color 5319e7 --description "Wayfinder map — the map issue holding notes, decisions, and fog"
gh label create wayfinder:research  --color 5319e7 --description "Wayfinder ticket — a question to investigate"
gh label create wayfinder:prototype --color 5319e7 --description "Wayfinder ticket — a throwaway prototype to build"
gh label create wayfinder:grilling  --color 5319e7 --description "Wayfinder ticket — a design decision to grill out"
gh label create wayfinder:task      --color 5319e7 --description "Wayfinder ticket — a concrete piece of work"
```

This repo's `Umbrella` issue type is a different thing: a parent that closes when its "Done means" holds, with no fog body and no wayfinder frontier semantics (see "Umbrella issues" above).
