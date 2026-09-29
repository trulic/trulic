---
name: whats-next
description: Rank the open work on the issue tracker and name the next issue to take, with the reason. Use when the user asks what to work on next, which umbrella or issue comes first, whether to take an umbrella or a standalone issue, or wants the backlog ordered. With "triage", also sort open issues that have no milestone or no parent.
---

# What's next

Answer one question from the tracker's live state: **which issue do I take next, and why?** Read the tracker every time. Do not answer from memory or from an earlier run, because issues close and change every day.

This skill reads and recommends. It changes nothing on the tracker unless the user tells you to apply a proposal. It starts no work, and it files no issues.

## Arguments

- No argument: rank the earliest open milestone that has open issues, and name the next issue in it.
- A milestone title (`v0.4`): rank that milestone.
- An issue number: if it is an umbrella, give its next child; otherwise say where the issue stands in the ranking and what blocks it.
- `triage`: do the default ranking, then sort the unplaced issues (see "Triage").

## Words

- **Unit**: the thing you rank. A unit is an open `Umbrella` with its children, or an open **standalone issue**, which is an issue with no open parent. Rank units against units. Never rank the child of an umbrella against another unit. A child moves only with its umbrella.
- **Stray child**: a child whose milestone differs from its umbrella's milestone. Rank it as a standalone unit in its own milestone, and report it under "Drift".
- **Next item** of a unit: for a standalone issue, the issue itself. For an umbrella, its first open child in sub-issue order that has no open blocker and no assignee. The umbrella body gives the build order and the reason, and the sub-issue list holds the same order.
- **Class** of an issue, from the first rule that matches:
  - **A**: the Priority field is `Urgent`. Or, when the field is empty: the defect gives a wrong `compile verify` verdict, emits code that means something other than the source, crashes a tool, or loses source.
  - **B**: `compile check` passes and the emitted C# does not compile, or it compiles and throws at run time where the source is total.
  - **C**: the docs say something the tool does not do, or a first-session step fails (install, init, compile, verify, edit in VS Code).
  - **D**: everything else: features, ergonomics, performance, refactors without a user-visible defect.

  These classes are the launch rule in `docs/planning/first-public-release.md`: A is T1, B is T2, and C is T3 and T4. When you set a class from the body and not from the Priority field, say so.
- **Class of a unit**: the highest class among its open items.

## Read the state

Use `gh`, or the GitHub MCP tools where `gh` is not available. Page through every list: a milestone can hold more than 100 issues.

```sh
# Open milestones in version order
gh api 'repos/trulic/trulic/milestones?state=open' \
  --jq 'sort_by(.title | ltrimstr("v") | split(".") | map(tonumber)) | .[] | "\(.number) \(.title) open=\(.open_issues)\n\(.description)\n"'

# Every open issue in one milestone (use milestone=none for the unplaced ones)
gh api --paginate 'repos/trulic/trulic/issues?milestone=<n>&state=open&per_page=100' \
  --jq '.[] | select(.pull_request | not) | {n: .number, title, type: .type.name,
        prio: ([.issue_field_values[]? | select(.issue_field_name == "Priority") | .single_select_option.name][0]),
        parent: (.parent_issue_url // "" | split("/") | last), blocked: .issue_dependencies_summary.blocked_by,
        blocking: .issue_dependencies_summary.blocking, who: [.assignees[].login]}'

# An umbrella's children, in sub-issue order
gh api 'repos/trulic/trulic/issues/<umbrella>/sub_issues?per_page=100' \
  --jq '.[] | "#\(.number) \(.state) blocked=\(.issue_dependencies_summary.blocked_by) who=\([.assignees[].login] | join(","))"'

# What blocks an issue, and what it blocks
gh api repos/trulic/trulic/issues/<n>/dependencies/blocked_by --jq '.[] | "#\(.number) \(.state) \(.title)"'
gh api repos/trulic/trulic/issues/<n>/dependencies/blocking --jq '.[] | "#\(.number) \(.state) \(.title)"'
```

Read the body of each unit you rank near the top: the class often needs it. Read an umbrella's comments as well as its body, because a comment can change the build order.

## Rank

All ordering logic lives here. Do not read an order from prose: not from a milestone description, not from a comment, and not from an earlier run. The one order you take from the tracker is sub-issue order inside an umbrella, because it records that umbrella's build order.

Apply the rules in this order. The first rule that separates two units decides.

1. **Milestone.** Rank units in the earliest open milestone first. Unplaced issues come last, and only in `triage`.
2. **Can it start?** Skip a unit whose next item does not exist: every open child is blocked or assigned. Name what stops it. An open blocker that is in scope becomes a candidate itself.
3. **Decisions go to the owner.** An open `Decision`, or an issue labelled `needs-decision`, is never the next item for an agent. List every one in scope under "Waiting on you". Put first the ones that block an open issue, then rank the rest by rules 4 to 8.
4. **Class.** A before B before C before D.
5. **Priority.** The highest Priority field value among the unit's open items: `Urgent`, `High`, `Medium`, `Low`, then empty.
6. **Unblocks the most.** The number of open issues that the unit's open items block, from the dependency links. More comes first.
7. **Smallest.** Fewer open items comes first, so units close sooner.
8. **Oldest.** The lower issue number comes first.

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
Next: #<n> <title> (<unit>, class <X>)
Why: <one sentence: the rule that put it first>

Then:
1. <unit> — next item #<n>, class <X>, <one-line reason>
2. …   (up to five)

Waiting on you:
- #<n> <decision> — frees #<n>, #<n>

Drift:
- <one line per mismatch>
```

Name each unit by its number and title the first time. Do not invent names for groups. When two units are equal under every rule, say so and give both.
