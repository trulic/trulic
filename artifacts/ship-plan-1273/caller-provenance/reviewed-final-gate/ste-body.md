## Problem

A caller edit can remove coverage from an unchanged callee outcome.
The diagnostic loses the former caller and row.
A proof report also loses these labels across CLI processes.
Cancellation can remove an active cycle before its resource use ends.
Dispose can then release resources that execution or an admitted edit still uses.

Before the caller change:

```text
trulic compile --report proofs=proofs
Clamp: then branch of `if (n < 0)` (line 5) is reached by no verify row.
```

## Solution

Keep safe former caller labels for each unchanged callee outcome.

After the same edit:

```text
Clamp: then branch of `if (n < 0)` (line 5) is reached by no verify row. Previously reached through Gate.App.Checkout: Checkout "checkout" row at 4:22.
```

Current verified rows alone supply coverage credit.
Stored labels remain advisory and never discharge an obligation.
Validate editor generations before history admission.
Preserve closed owners during partial callbacks.
Keep the CLI history file separate from the proof cache.
Keep each quick fix on the callee.
Preserve the supplied root when a proof report requests a query.
Bypass only the proof cache so each query receives a fresh discharge.
Keep null-root runs free of disk writes.
Preserve history after cancellation, analysis errors and incomplete execution.

Keep unfinished resource ownership separate from active cancellation ownership.
Register driver calls and background work before shutdown can inspect them.
Keep the five-second shutdown wait.
Release resources after unfinished users complete.
Keep shared worker resources until each retired scheduler releases its resources.
The gated regression fails before this lifecycle change.
The relation to earlier natural timeouts remains unproven.

Fresh normal checks pass 1,282 LSP, 48,218 E2E and 315 CLI cases.
The retained verification run passes 3,712 cases at d3983.
Retained runs at 0c14 pass 12,772 compiler, 412 framework and 69 analyzer cases.
Source, reference, reader and managed code checks support these retained results.
The matrix for seven projects combines 49,815 fresh and 16,965 retained cases.
Two coverage merges agree: 97.70% of lines and 90.89% of branches.
The minimums remain 97% and 90.5%.
Fresh benchmark smoke executes 39 classes and 182 methods.
The final gate for the authored corpus checks 76 cases after the evidence enters the index.
Root artifacts remain unchanged without another measurement.
The separate CLI parser repair remains outside this PR.

These repairs have independent source approval.
Parent publication, review thread closure and full current-head CI remain required.
Earlier failures and diagnostic observations keep their original attribution.
No new merge authority or review allowance follows.
