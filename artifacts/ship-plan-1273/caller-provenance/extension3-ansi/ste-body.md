## Problem

A caller edit can remove coverage from an unchanged callee outcome.
The diagnostic loses the former caller and row.
A proof report also loses these labels across CLI processes.
CI color codes can precede the diagnostic prefix.
The test extractor then reads zero diagnostics although the CLI emits one.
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

Remove only SGR presentation codes in the test extractor.
Preserve complete diagnostic bodies, counts, locations and former caller labels.
Keep other control codes significant.
Cross plain and colored processes, wrapped text, and changed, missing and extra messages.
The corrected regression reports seven failures before the change.
Full CLI passes 334 cases after the change.
The complete caller class passes 24 cases under explicit CI colors.

Merge the required official main dependency at 3a27d56d.
Fresh normal checks pass 1,284 LSP and 49,103 E2E cases.
Fresh verification partitions pass 3,727 cases without overlap.
Fresh compiler, framework and analyzer checks pass 12,842, 412 and 69 cases.
The seven complete projects pass 67,771 cases.
The first compiler run does not establish the child configuration.
Four later cases pass with the recorded Release DLL and PDB.
The launch metadata keeps its separate byte attribution.
Five fresh collectors replace the historical reports for changed dependencies.
Two coverage merges agree: 97.71% of lines and 90.91% of branches.
The minimums remain 97% and 90.5%.
Fresh benchmark smoke executes 39 classes and 182 methods.
The final gate for the authored corpus checks 76 cases after the evidence enters the index.
Root output blobs match the pinned main dependency.
No local root measurement or regeneration occurs.
The separate CLI parser repair remains outside this PR.

Earlier repairs retain their recorded source approvals.
This bounded repair requires one fresh independent delta review.
Parent publication, review thread closure and full current-head CI remain required.
Earlier failures and diagnostic observations keep their original attribution.
No new merge authority or review allowance follows.
