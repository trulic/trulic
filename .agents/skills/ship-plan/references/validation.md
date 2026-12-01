# Validation and command output

## Preserve evidence, return compact results

Save full build, test, and CI logs under the plan's artifact directory. Prefer
native structured reports for test counts and outcomes. Capture the process
exit code before another command or pipeline can overwrite it; verify completion
and that the expected tests actually executed. A success string alone is not
evidence of a successful run. Missing counts stay unknown, not zero.

Return the command and working directory, tested revision, exit code, execution
status, executed/pass/fail/skip counts when applicable, failure details, and
artifact paths. If failures are numerous, include their exact count and link a
complete failure list; mark any displayed excerpt as partial. Include warnings
that affect validity. Do not repeatedly print progress output or whole logs.
Keep long-running processes observable through their log and process handle;
read targeted progress on a meaningful event or due status check.

## One validation record

Keep `artifacts/ship-plan-<id>/validation.md` as the shared index. Give each run
a stable ID and record its command/filter, working directory, source SHA,
relevant environment/configuration, exit and completion status, test counts,
and log/report paths. For uncommitted code, identify the dirty patch or saved
diff as well as HEAD; do not label it as a clean commit's result. Link each
requirement to its relevant evidence, including demonstrated-red regressions.

Builders write records for their runs. State, build reports, and reviews cite
record IDs instead of copying result tables. Preserve prior records when a new
run supersedes them; mark applicability to the current head separately. External
CI evidence includes the run URL, tested SHA, and required check results.

## Decide what a change invalidates

After an edit or base change, identify affected code, dependencies, configuration,
generated surfaces, and tested assumptions. Record which checks need reruns and
why retained evidence still applies. Never relabel an old run as a new-head run.
When impact is uncertain, broaden validation enough to resolve that uncertainty.

Run affected local checks. Documentation changes can require snippet compilation,
citation, prose, or generated-document checks; they do not automatically require
every runtime suite. Reuse unaffected local evidence when its assumptions hold.
Repository-required final gates remain mandatory, including any explicitly
required full local suite. Required CI must satisfy the actual current head and
base under branch policy; earlier local results cannot replace it. The one
exception is a recorded answer to merge on local evidence under
[When GitHub Actions is blocked](../SKILL.md#when-github-actions-is-blocked):
then the full local gate on the exact current head stands in for it.

Reviewers inspect this evidence before repeating tests. Run additional checks
only for a concrete gap, invalidated assumption, or reproduction. A compact
summary is navigation to complete evidence, not a substitute for inspecting the
relevant failures or proving that a gate completed.

## Local CI gate

The gate is the plan's one full local run per PR. During the build and the
review rounds, run only the focused checks for the change and its demonstrated
failing regressions, not the whole suite. Run the gate on the exact head that
the PR will publish, last before the draft: after the local loop approves,
after the simplification check, after any review that stands in for Copilot
and needs no PR, and after the rebase onto `origin/main`. Do not start the gate
while a review, verifier, or delta check of the same PR is pending; a finding
would discard the run. Run local checks on the
current operating system. GitHub CI owns validation on other operating systems;
do not provision, start, repair or restart WSL, VMs, containers or remote hosts
solely to reproduce those jobs unless the user explicitly requests it.

The workflow files under `.github/workflows/` are the source of truth. Read the
`pull_request` jobs in `dotnet-tests.yml`, `analyzer.yml`, and `extension.yml`,
and run the affected steps that apply to the current operating system:

- Build and test in Release (`-c Release`), not Debug. IL-reading gates can
  differ between the two.
- Set `TRULIC_GRIDS=sampled`, as CI does on a pull request.
- Always run the `dotnet-tests.yml` `suites` and `e2e` jobs' test projects, and the
  `workflow-gates` filter.
- Run `benchmark-smoke` when a benchmark input or the default severity of a
  compiler diagnostic changes.
- Run the analyzer, extension, `trulic` (docs and baseline drift), and platform jobs
  (`windows-collation`, `timezone`) when the change touches their inputs.

Record the gate as one validation record per command, with the head SHA. List
other-OS jobs as CI-only, not as local passes or blockers. Record other jobs
that cannot run on this machine as not run, with the reason.

The gate permits draft creation, Copilot review, and publication on that exact
head when every applicable native job passes. Other-OS jobs need no local
waiver or checkpoint; required CI must run them. For other gaps, advancement
is permitted only when the jobs
cannot run on this machine and a decision under the checkpoint mode explicitly
authorizes those gaps. Record that authorization in `state.md` and name each
gap in the PR body. An authorized gap remains unrun locally; it is not a pass.
A failed runnable job blocks advancement. Required CI must pass on the current
head before merge, including jobs that could not run locally, except under a
recorded answer to merge on local evidence.

When the gate fails, fix the cause and rerun the failed test projects in full
and the checks whose inputs the fix touches. Do not rerun other passing jobs.
A fix that is [mechanical](../SKILL.md#mechanical-follow-through), such as a
snapshot refreshed from reviewed code, a renamed scratch input, or a corrected
path, needs no reviewer: the coordinator reads its delta and records it in
`state.md`. A fix that changes production behavior, a test assertion or an
expected outcome, or that needed an investigation, goes to the existing
reviewer as one delta check before the draft. That check is the PR's next
round.

The same rule covers a later edit: rerun the test projects and checks it
affects, not the whole gate, and refresh any authorization for remaining
non-OS machine gaps.

Do not repeat the gate because `origin/main` moved after the rebase. Integrate
the new base before the draft only for a conflict, or when its new commits
touch this PR's files or the code it depends on. Then run the checks that the
integration affects. Required CI on the published head covers the rest.
