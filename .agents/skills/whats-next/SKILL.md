---
name: whats-next
description: Rank the open work on the issue tracker and name the next issue to take, with the reason. Use when the user asks what to work on next, which umbrella or issue comes first, whether to take an umbrella or a standalone issue, or wants the backlog ordered. With "triage", also sort open issues that have no milestone or no parent.
---

# What's next

Answer one question from the tracker's live state: **which issue do I take next, and why?** Read the tracker every time. Do not answer from memory or from an earlier run, because issues close and change every day.

This skill reads and recommends. It changes nothing on the tracker unless the user tells you to apply a proposal. It starts no work, and it files no issues.

## Arguments

- No argument: rank the earliest open milestone that has open issues, and name the next unit in it.
- A milestone title (`v0.4`): rank that milestone.
- An issue number: if it is an umbrella, give its next item; otherwise say where the issue stands in the ranking and what blocks it.
- `triage`: do the default ranking, then sort the unplaced issues (see "Triage").

## Words

- **Unit**: the thing you rank. A unit is an open issue with no open parent: a **top-level umbrella**, or a **standalone issue**. Rank units against units. A child never ranks against a unit. It moves with its top-level umbrella, also when the child is itself an umbrella (an umbrella can be the child of another umbrella).
- **Items** of a unit: for a standalone issue, the issue itself. For an umbrella, every open descendant that is not an umbrella, at every depth, except a stray child and its subtree: they form their own unit, and no work counts twice. An item that is in flight is not an item: the work is already under way. Rules 3 to 6 under "Rank" read the items.
- **In flight**: an implementation issue has a [native status](../../../docs/agents/issue-tracker.md#issue-status) in the `started` category (**In progress** or **In review**), or an open pull request works on the issue or one of its ancestors. A status on an umbrella leaves its children eligible. An open PR that works on an umbrella puts the umbrella and every descendant in flight.
- **Stray child**: a child, at any depth, whose milestone differs from its top-level umbrella's milestone. As the one exception to the rule above, rank it as a unit in its own milestone, together with its own descendants, and report it under "Drift".
- **Next item** of a unit: for a standalone issue, the issue itself. For an umbrella, walk its sub-issue list in order and take the first child that passes. Skip a closed child, an assigned child, a child that is in flight, a child with an open blocker, and a stray child. When the child is an umbrella, walk its sub-issue list the same way: if the walk finds an item, that item is the next item; if not, go on to the parent's next child. The umbrella body gives the build order and the reason, and the sub-issue list holds the same order.
- **Class** of an issue, from the first rule that matches:
  - **A**: the Priority field is `Urgent`. Or, when the field is empty: the defect gives a wrong `trulic compile` verdict, emits code that means something other than the source, crashes a tool, or loses source.
  - **B**: analysis passes and the emitted C# does not compile, or it compiles and throws at run time where the source is total.
  - **C**: the docs say something the tool does not do, or a first-session step fails (install, init, compile, verify, edit in VS Code).
  - **D**: everything else: features, ergonomics, performance, refactors without a user-visible defect.

  These classes are the launch rule in `docs/planning/first-public-release.md`: A is T1, B is T2, and C is T3 and T4. When you set a class from the body and not from the Priority field, say so.
- **Decision**: an open issue of type `Decision`, or one labelled `needs-decision`. A decision is work like any other item. It is never skipped and never blocked because it is a decision, and it can be the next item. The owner makes it, so the report marks it. A decision takes the highest class and the highest Priority among the open issues it blocks, when these are higher than its own: an unmade decision holds that work back.
- **Class of a unit**: the highest class among its open items.

## Read the state

Use `gh`, or the GitHub MCP tools where `gh` is not available. Page through every list, milestones included: a milestone can hold more than 100 issues. A `--jq` filter runs once per page, so collect the pages first when the filter sorts.

```sh
# Open milestones in version order
# (a title that is not a version number sorts first; place it by hand)
gh api --paginate --slurp 'repos/trulic/trulic/milestones?state=open&per_page=100' \
  | jq -r 'add | sort_by(.title | ltrimstr("v") | split(".") | map(tonumber? // 0)) | .[] | "\(.number) \(.title) open=\(.open_issues)\n\(.description)\n"'

# Every open issue in one milestone (use milestone=none for the unplaced ones)
gh api -H 'X-GitHub-Api-Version: 2026-03-10' --paginate 'repos/trulic/trulic/issues?milestone=<n>&state=open&per_page=100' \
  --jq '.[] | select(.pull_request | not) | {n: .number, title, type: .type.name,
        prio: ([.issue_field_values[]? | select(.issue_field_name == "Priority") | .single_select_option.name][0]),
        parent: (.parent_issue_url // "" | split("/") | last), blocked: .issue_dependencies_summary.blocked_by,
        blocking: .issue_dependencies_summary.blocking, who: [.assignees[].login], status}'

# An umbrella's children, in sub-issue order
gh api -H 'X-GitHub-Api-Version: 2026-03-10' --paginate 'repos/trulic/trulic/issues/<umbrella>/sub_issues?per_page=100' \
  --jq '.[] | "#\(.number) \(.state) \(.type.name) blocked=\(.issue_dependencies_summary.blocked_by) who=\([.assignees[].login] | join(",")) status=\(.status.name) category=\(.status.category)"'

# What blocks an issue, and what it blocks
gh api repos/trulic/trulic/issues/<n>/dependencies/blocked_by --jq '.[] | "#\(.number) \(.state) \(.title)"'
gh api repos/trulic/trulic/issues/<n>/dependencies/blocking --jq '.[] | "#\(.number) \(.state) \(.title)"'
```

**Find the work in flight.** Use native status to catch an issue whose builder has started before there is a PR. A missing status gives no evidence of a start. Read every open pull request and the issues it works on:

```sh
# Open PRs: the issues each one closes, and every issue its title or body names
gh api graphql --paginate --slurp -f query='query($endCursor: String) {
  repository(owner: "trulic", name: "trulic") {
    pullRequests(states: OPEN, first: 100, after: $endCursor) {
      pageInfo { hasNextPage endCursor }
      nodes { number title isDraft headRefName body
        closingIssuesReferences(first: 50) { nodes { number } } } } } }' \
  | jq -r '[.[].data.repository.pullRequests.nodes[]] | .[]
      | "PR #\(.number) draft=\(.isDraft) \(.headRefName) closes=\([.closingIssuesReferences.nodes[].number] | join(","))"
        + " names=\([(.title + " " + (.body // "")) | scan("(?:#|/issues/)([0-9]+)") | .[0]] | unique | join(","))"'
```

A closing reference (`Closes #<n>`, `Fixes #<n>`, or a link in the PR sidebar) puts the issue in flight. A PR that names an issue without a closing keyword (`Part of #<n>`, `Refs #<n>`) puts it in flight only when the PR does that issue's work. Read the PR to decide: "see #<n>" for context is not work on #<n>. When an issue in scope has no PR in this list but its branch name holds its number, read that branch's PR the same way.

**Check that you can see Priority.** The Priority field is visible to organization members only. A token without that access reads every value as empty, and the ranking is then wrong with no error. Count the in-scope issues that show a Priority value. If the count is zero, stop. Tell the user that either the token cannot see the field or no issue in scope has one, and do not rank until they confirm which. Where the GitHub MCP `list_issue_fields` tool is available and lists `Priority`, the field is visible.

**Class every item in scope.** Take class A from the Priority field when it says `Urgent`. Otherwise read the item's body and its comments, because a comment can correct what the body says about the defect. Never take an order from a body or a comment.

## Rank

All ordering logic lives here. Do not read an order from prose: not from a milestone description, not from a comment, and not from an earlier run. The one order you take from the tracker is sub-issue order inside an umbrella, because it records that umbrella's build order.

Apply the rules in this order. The first rule that separates two units decides.

1. **Milestone.** Rank units in the earliest open milestone first. Unplaced issues come last, and only in `triage`.
2. **Can it start?** Skip a unit that is in flight, and a unit that has no next item: the walk found only closed, assigned, in-flight, blocked or stray children. Name what stops it, with the PR number when a PR stops it. An open blocker that is in scope becomes a candidate itself.
3. **Class.** A before B before C before D.
4. **Priority.** The highest Priority field value among the unit's open items: `Urgent`, `High`, `Medium`, `Low`, then empty.
5. **Unblocks the most.** The number of open issues that the unit's open items block, from the dependency links. More comes first. A decision that gates work often wins here.
6. **Smallest.** Fewer open items comes first, so units close sooner.
7. **Oldest.** The lower issue number comes first.

A stray child ranks by these rules like any standalone unit.

**How the owner changes the order.** Change the data, not a description. Move an issue to another milestone, set its Priority, add a "blocked by" link, or reorder an umbrella's sub-issues. The next run reads the change.

## Check the tracker against itself

Report every mismatch you meet under "Drift". Do not fix it unless the user asks.

- The umbrella body states a build order and the sub-issue list is in a different order.
- An umbrella has no open children. Its "Done means" section decides whether it can close.
- A closed umbrella has an open child.
- A stray child (see "Words").
- A child is blocked by an issue that is closed. GitHub counts only open blockers, so this is only a stale link.
- An issue in a milestone has no Priority, and its class is A.
- A milestone description states an order of work. The order belongs to this skill, so the description should state only scope.

## Triage

Only when the user asks for `triage`. Take every open issue with no milestone, and every open issue in a milestone with no parent that is not an umbrella. For each one, propose:

- **A parent**, when the issue's cause is the cause an open umbrella states in its "The cause" section, or in the first paragraph of an older umbrella. A shared symptom is not a shared cause. Propose no parent when the match is not clear.
- **A milestone**, from its class. A and B block the first public release, so propose the earliest open milestone for A and the release milestone for B. Propose C for the release milestone when it fixes a first-session step or a false doc, and otherwise no milestone. Propose no milestone for D. Keep `deferred` and `post-1.0` issues out of every milestone.
- **A Priority**, only for class A (`Urgent`), and only when the field is empty.

Give the proposals as one table: issue, class, proposed parent, proposed milestone, proposed Priority, and the reason in one sentence. Apply them only when the user says so. To attach a child, use its database id (`gh api repos/trulic/trulic/issues/<n> --jq .id`) with `gh api --method POST repos/trulic/trulic/issues/<parent>/sub_issues -F sub_issue_id=<id>`.

## Report

Keep it short. Use this shape and leave out any empty section.

```
Next: #<unit> <title> (umbrella | standalone, class <X>)
Why: <one sentence: the rule that put it first, and the item that decided it>
Start with: #<n> <title>[, decision for the owner]   (umbrella only: its next item)

Then:
1. <unit> — next item #<n>, class <X>, <one-line reason>
2. …   (up to five)

Open decisions, in rank order:
- #<n> <decision> — class <X>, frees #<n>, #<n>

In flight:
- PR #<n> — works on #<n>[, #<n>]; takes <unit> out of the ranking | takes #<n> out of <unit>
- #<n> <title> — <native status>, where the PR list does not account for the issue

Drift:
- <one line per mismatch>
```

**Name the unit, not the child.** "Next" is always a unit. When the unit is an umbrella, name its top-level umbrella, also when a child decided the rank: a child with Priority `Urgent` or `High`, or a class A child. Name that child in "Why", and give the umbrella's next item in "Start with". Take the umbrella as a whole, because its body holds the cause, the build order and "Done means" that the child needs. A stray child is a unit of its own, so name it and not its umbrella.

**Check "Next" for work in flight once more.** Before you report, confirm the implementation items' current statuses and check whether an open PR works on the unit you name, on its next item, on the item that decided its rank, or on any ancestor of these. If you find work in flight, rank again and list the evidence under "In flight".

When the next item is a decision, give the options its body lists in one line each, so the owner can decide at once. Name each unit by its number and title the first time. Do not invent names for groups. When two units are equal under every rule, say so and give both.
