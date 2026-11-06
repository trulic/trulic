## Problem

A caller edit can remove coverage from an unchanged callee outcome.
The diagnostic loses the former caller and row.
The proof report also loses these labels across CLI processes.

Before the change:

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
Preserve snapshots after cancellation, analysis errors and incomplete execution.
Check actual proof artifacts across separate CLI processes.

Independent source review approves the local delta.
The native gate remains blocked before a push.
The full CLI and verification tests pass.
The final restored full LSP run reports two failed cases.
The private-obligation CodeLens test receives no measured owner.
The proof-only edit test reaches its deadline.
All nine ClosedRerun cases pass in this run.
The cause remains unexplained.
The E2E and coverage gates remain held.
The parent must resolve this gate checkpoint before a push.
The parent owns the batched push and existing thread closure.
CI on the new head remains pending.
No repeat Copilot request follows.
The separate CLI parser repair remains outside this PR.
CP-I2 and F2 triggers remain unexplained.
Drive READY and wait for the parent's merge instruction.
