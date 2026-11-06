## Problem

Cancellation removes a background cycle from the active list before execution returns.
Dispose drains that list and can dispose resources that execution or a pending edit still uses.
A gated removal then fails to complete.

## Solution

Keep unfinished resource ownership separate from active cancellation ownership.
Register driver calls and background work before shutdown can inspect them.
Keep the five-second shutdown wait.
Release resources after unfinished users complete.
Keep shared worker resources alive until each retired scheduler releases its resources.

The committed regression fails before the change.
The final focused checks pass90 cases, including25 new lifecycle controls.
The relation to the earlier natural timeouts remains unproven.
Full normal LSP, E2E and coverage gates remain held for parent review.
The approved proof-report history fix remains unchanged.
No external publication or readiness claim follows from this source checkpoint.
