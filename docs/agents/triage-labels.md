# Triage Labels

The skills speak in terms of five canonical triage roles. This file maps those roles to the actual label strings used in this repo's issue tracker.

| Label in mattpocock/skills | Label in our tracker | Meaning                                  |
| -------------------------- | -------------------- | ---------------------------------------- |
| `needs-triage`             | `needs-triage`       | Maintainer needs to evaluate this issue  |
| `needs-info`               | `needs-detail`       | Waiting on reporter for more information |
| `ready-for-agent`          | `ready-for-agent`    | Fully specified, ready for an AFK agent  |
| `ready-for-human`          | `ready-for-human`    | Requires human implementation            |
| `wontfix`                  | `wontfix`            | Will not be actioned                     |

When a skill mentions a role (e.g. "apply the AFK-ready triage label"), use the corresponding label string from this table.

Triage labels carry **workflow state only**. The *kind* of an issue is its GitHub issue type (`Bug`, `Feature`, `Task`, `Decision`, `Umbrella`) — see [`issue-tracker.md`](issue-tracker.md).

## Repo state

All five labels exist on the GitHub repo, so any of them can be applied directly.

Related existing labels that are *not* used for triage:

- `needs-decision` — specified but blocked on a maintainer design call (distinct from `needs-info`, which awaits the reporter). Pair it with the `Decision` issue type.
- `deferred` / `post-1.0` — consciously pushed back; not the same as `wontfix`.
- `blocked` — waiting on a prerequisite issue or PR, not on triage.

Edit the right-hand column above if the mapping changes later.
