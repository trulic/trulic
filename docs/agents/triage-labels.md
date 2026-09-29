# Triage Labels

The skills speak in terms of five canonical triage roles. This file maps those roles to the actual label strings used in this repo's issue tracker.

| Label in mattpocock/skills | Label in our tracker | Meaning                                  |
| -------------------------- | -------------------- | ---------------------------------------- |
| `needs-triage`             | `needs-triage`       | Maintainer needs to evaluate this issue  |
| `needs-info`               | `needs-detail`       | Waiting on reporter for more information |
| `ready-for-agent`          | `ready-for-agent`    | Fully specified, ready for an AFK agent  |
| `ready-for-human`          | `ready-for-human`    | Requires human implementation            |
| `wontfix`                  | `wontfix`            | Will not be actioned                     |

When a skill mentions a role (e.g. "apply the AFK-ready triage label"), use the corresponding label string from this table. Edit the right-hand column if the mapping changes later.

Triage labels carry **workflow state only**. The *kind* of an issue is its GitHub issue type (`Bug`, `Feature`, `Task`, `Decision`, `Umbrella`) — see [`issue-tracker.md`](issue-tracker.md).

## Repo state

All five labels exist on the GitHub repo, so any of them can be applied directly.

Related existing labels that are *not* used for triage:

- `needs-decision` — specified but blocked on a maintainer design call (distinct from `needs-info`, which awaits the reporter). Pair it with the `Decision` issue type.
- `deferred` / `post-1.0` — consciously pushed back; not the same as `wontfix`.
- `blocked` — waiting on a prerequisite issue or PR, not on triage. Record the prerequisite itself as a native "blocked by" dependency (see [`issue-tracker.md`](issue-tracker.md#work-order)).

## Priority

Priority is the organization's **Priority issue field**, not a label. The options are `Urgent`, `High`, `Medium` and `Low`. The `priority: *` labels were retired on 2026-09-29. Their values moved to the field, and `priority: critical` became `Urgent`.

- Use `Urgent` only for a defect that gives a wrong result or destroys work: a wrong `compile verify` verdict, emitted code that means something other than the source, a compiler crash, or source that a tool loses. `High`, `Medium` and `Low` keep the meaning the labels had.
- Set it in the issue sidebar, or with the GitHub MCP `issue_write` tool: `issue_fields: [{"field_name": "Priority", "field_option_name": "High"}]`.
- Read it with `gh api repos/trulic/trulic/issues/<number> --jq '.issue_field_values[] | select(.issue_field_name == "Priority") | .single_select_option.name'`.
- The field is visible to organization members only.

Priority says how much an issue matters. It does not say which issue to take next. For that, see [`issue-tracker.md`](issue-tracker.md#work-order).
