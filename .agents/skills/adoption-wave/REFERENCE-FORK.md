# Reference forks

Use this mode for an existing fork that must stay runnable as a sample. Keep the upstream history and a dedicated adoption branch. Leave unrelated code, tests and build policy intact.

## Before wave 0

Record the upstream SHA, SDK, configuration and reproducible commands. Restore, build, start the app and run its original tests. Capture test identities, outcomes, skips and process exit codes. Keep these notes outside the first commit.

Make the **first new commit** the .NET 11 upgrade and only the compatibility edits it requires. Repeat the same checks. Explain each compatibility edit and resolve any new failures or missing tests before proceeding. Record pre-existing failures separately. If the host already targets .NET 11, record that fact and skip the upgrade.

## Wave 0

Follow [Bootstrap](BOOTSTRAP.md). Make one separate setup commit with both baseline results, the pinned toolchain, setup instructions, a minimal verified module and CI. A clean checkout must restore the pinned packages or build them from the recorded Trulic revision without machine-specific paths.

Run the host build and unchanged suite in CI. After setup and each port, compare original test identities, outcomes and skips with the .NET 11 baseline. Investigate every difference, including missing tests that new tests mask in the totals. Track added tests separately.

Run `trulic compile` and check for stale generated docs and mutation evidence. Verify the setup from a clean checkout before the first port.

## Each specification

Follow the [wave steps](SKILL.md#steps) for one specification. Preserve upstream tests and assertions. Add separate checks where coverage is missing.

Run the same inputs through the .NET 11 host before and after the port. Freeze time, configuration and external facts. Compare complete results, exceptions, rejection details, state changes and events. Include each [rule finding](PORTING.md#account-for-the-rule) and cases on both sides of each new check. Keep expected policy independent of observed output.

Explain every difference. A changed business outcome needs an authorized, separate change before the port can claim parity. Retain the original evidence and use the corrected host revision for the next comparison.

If a decision or compiler refusal blocks the port, keep the host implementation active. Commit only the findings and [updated report](REPORT.md). Include the input, observed outcome, diagnostic or proposed outcome, and the condition for resuming. Mark the specification open. Resume it when that condition holds.

For performance-sensitive rules, compare the same workload under the same conditions. Record build, verification or runtime costs relevant to the change.

Commit one buildable specification with its adapter, evidence, generated docs and findings. Keep host corrections and Trulic fixes separate. On a toolchain upgrade, rerun the comparisons and CI checks before the next port.
