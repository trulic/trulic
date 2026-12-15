# Triage Labels

Triage labels carry workflow state: `needs-triage`, `needs-detail` (waiting on the reporter), `ready-for-agent`, `ready-for-human`, and `wontfix`. All five exist on the repo.

The *kind* of an issue is its GitHub issue type (`Bug`, `Feature`, `Task`, `Decision`, `Umbrella`) — see [`issue-tracker.md`](issue-tracker.md).

Related labels outside triage:

- `needs-decision` — specified but blocked on a maintainer design call (distinct from `needs-detail`, which awaits the reporter). Pair it with the `Decision` issue type.
- `deferred` / `post-1.0` — consciously pushed back; not the same as `wontfix`.
- `blocked` — waiting on a prerequisite issue or PR, not on triage. Record the prerequisite itself as a native "blocked by" dependency (see [`issue-tracker.md`](issue-tracker.md#work-order)).

## Priority

Priority is the organization's **Priority issue field**, not a label. The options are `Urgent`, `High`, `Medium` and `Low`.

- Use `Urgent` only for a defect that gives a wrong result or destroys work: a wrong `trulic compile` verdict, emitted code that means something other than the source, a compiler crash, or source that a tool loses.
- Set it in the issue sidebar, or with the GitHub MCP `issue_write` tool: `issue_fields: [{"field_name": "Priority", "field_option_name": "High"}]`.
- Read it with `gh api repos/trulic/trulic/issues/<number> --jq '.issue_field_values[] | select(.issue_field_name == "Priority") | .single_select_option.name'`.
- The field is visible to organization members only.

Priority says how much an issue matters. It does not say which issue to take next. For that, see [`issue-tracker.md`](issue-tracker.md#work-order).
