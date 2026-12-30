# Issue tracker: GitHub

Issues and specs for this repo live as GitHub issues in `trulic/trulic`. Use the `gh` CLI for all operations — it infers the repo from `git remote -v` automatically when run inside a clone.

## Conventions

- **Create an issue**: `gh issue create --title "..." --body "..."`. Use a heredoc for multi-line bodies.
- **Read an issue**: `gh issue view <number> --json number,title,body,labels,comments`. Read every comment: a comment can supersede the body. `gh issue view --comments` prints a Projects (classic) deprecation error and nothing else. The type is not a `gh issue view` field; read it with `gh api repos/trulic/trulic/issues/<number> --jq .type.name`.
- **List issues**: `gh issue list --state open --json number,title,body,labels,comments --jq '[.[] | {number, title, body, labels: [.labels[].name], comments: [.comments[].body]}]'` with appropriate `--label` and `--state` filters.
- **Comment on an issue**: `gh issue comment <number> --body "..."`
- **Apply / remove labels**: `gh issue edit <number> --add-label "..."` / `--remove-label "..."`
- **Close**: `gh issue close <number> --reason completed --comment "..."`. Use `--reason "not planned"` for work that will not be built and `--duplicate-of <number>` for a duplicate.

## Age of an issue

The date of the body is its last edit, or the creation date if nobody edited it. `updatedAt` also moves with labels and comments, so it does not date the text. This command prints the date of the body, then the issues and PRs that reference the issue. One that closed or merged after that date can have overtaken it.

```sh
gh api graphql -F n=<number> -f query='query($n:Int!){repository(owner:"trulic",name:"trulic"){issue(number:$n){createdAt lastEditedAt timelineItems(last:50,itemTypes:CROSS_REFERENCED_EVENT){nodes{... on CrossReferencedEvent{source{... on Issue{number state closedAt title} ... on PullRequest{number state closedAt title}}}}}}}}' --jq '.data.repository.issue | "body: \(.lastEditedAt // .createdAt)", (.timelineItems.nodes[].source | "#\(.number) \(.state) \(.closedAt // "-") \(.title)")'
```

## Issue status

GitHub's native issue status shows where implementation stands. Set **In progress** when a builder starts the work, even before a draft PR exists. **In progress** and **In review** are in the `started` category. See [Ship-plan intake](../../.agents/skills/ship-plan/SKILL.md#check-for-work-in-progress) for how the skill handles issues already underway. [Native issue API](https://docs.github.com/en/rest/issues/issues#update-an-issue)

```sh
gh api -H 'X-GitHub-Api-Version: 2026-03-10' repos/trulic/trulic/issues/<number> --jq '{state, status: .status.name}'
gh api --method PATCH -H 'X-GitHub-Api-Version: 2026-03-10' repos/trulic/trulic/issues/<number> -f 'status=In progress' --jq '{state, status: .status.name}'
```

Set it on an open issue whose status is empty, **Backlog**, or **Todo**, and check that the response shows **In progress**. If the API refuses, report the missed update and continue.

GitHub moves issues linked to a draft PR to **In review** when the PR becomes ready for review. It sets **Done** when an issue closes as completed. Let those events drive the later statuses. Closing keywords create links only for PRs that target the default branch. [GitHub issue status preview](https://github.blog/changelog/2026-11-23-issue-statuses-and-repository-boards-are-in-public-preview/) · [Linking a pull request](https://docs.github.com/en/issues/tracking-your-work-with-issues/using-issues/linking-a-pull-request-to-an-issue)

A pause or handoff keeps the issue in progress. If the work is abandoned, the owner can return the issue to **Todo** or **Backlog**.

### Work already underway

Treat an open issue as underway when its native status is **In progress** or **In review**, or when an open PR implements it. A started status on an umbrella covers its descendants. An open PR that implements an ancestor issue also covers its descendants.

A GitHub closing reference or a link in the PR sidebar identifies work on an issue. For other references in the PR title, body, or branch name, check what the PR implements. A PR for a child can cite the umbrella for context.

## Issue types

Every issue gets a GitHub **issue type** — `Bug`, `Feature`, `Task`, `Decision`, or `Umbrella` — set on the issue's type field, not as a label. The type carries the *kind*; triage labels carry only *workflow state* (see [`triage-labels.md`](triage-labels.md)); the remaining labels carry orthogonal axes (`area: *`, `large`, `deferred`/`post-1.0`, `breaking-change`). Priority is an issue field, not a label (see [`triage-labels.md`](triage-labels.md#priority)).

Use `Decision` when the blocker is a call only a human can make, and re-type it to `Bug`/`Feature`/`Task` once decided. A `Decision` issue with one section per question, such as the one a [ship-plan handoff](../../.agents/skills/ship-plan/SKILL.md#file-what-does-not-ship) files, keeps its type: put each answer's work in its own issue or an existing group, link it from the section, and close the `Decision` issue when every section has an answer.

### Umbrella issues

An `Umbrella` is the parent of a set of GitHub sub-issues. The children carry their own types, `Decision` included. The umbrella's body holds what no child can: the cause the children share, the build order and the reason for it, the dependencies on issues outside the set, and a "Done means" section that states when the umbrella closes. "Done means" can ask for more than the children, so an umbrella closes when that section holds. An umbrella can be the child of another umbrella.

- **List the children**: `gh api repos/trulic/trulic/issues/<number>/sub_issues --jq '.[] | "#\(.number) \(.type.name) \(.state) \(.title)"'`.
- **Find the parent**: `gh api graphql -f query='{ repository(owner:"trulic", name:"trulic") { issue(number:<number>) { parent { number title } } } }'`.
- **Progress**: `gh api repos/trulic/trulic/issues/<number> --jq .sub_issues_summary`.
- **Add a child**: `gh api --method POST repos/trulic/trulic/issues/<parent>/sub_issues -F sub_issue_id=<child-db-id>`, where the id is the child's database id (`gh api repos/trulic/trulic/issues/<child> --jq .id`), the same id form the dependency endpoint below takes.
- **Reorder a child**: `gh api --method PATCH repos/trulic/trulic/issues/<parent>/sub_issues/priority -F sub_issue_id=<child-db-id> -F after_id=<sibling-db-id>` (or `-F before_id=<sibling-db-id>`). Both ids are database ids.

## Work order

The order of work comes from four places, one question each.

| Question | Tool | Where it is written |
| --- | --- | --- |
| Which release needs it? | Milestone | Membership. The description states the scope and the rule for membership, never an order. |
| In which order inside a cause group? | Sub-issue order | The umbrella's sub-issue list. It matches the build order in the umbrella body, which gives the reason. |
| What must be done first? | Native "blocked by" dependency | The child issue. Use it for a hard prerequisite only, usually a `Decision` that gates an implementation. A preferred order is sub-issue order, not a dependency. |
| How much does it matter? | Priority field | See [`triage-labels.md`](triage-labels.md#priority). |

- **Add a dependency**: `gh api --method POST repos/trulic/trulic/issues/<child>/dependencies/blocked_by -F issue_id=<blocker-db-id>`, where the id is the blocker's database id (`gh api repos/trulic/trulic/issues/<n> --jq .id`). `issue_dependencies_summary.blocked_by` counts the open blockers.
- When you change an umbrella's build order in its body, reorder its sub-issues in the same session, so the list and the body agree.
