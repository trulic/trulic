---
status: accepted
date: 2026-12-29
---

# ADR-0120. Preview release migrations before any edit

An upgrade can rename a generated type and also change how a C# caller enters an alias ([#2127](https://github.com/trulic/trulic/issues/2127)).
A mechanical cast can turn a rejected input into an exception. Only the author knows which inputs the application trusts.

Ship the [migration](../guide/tooling/README.md#upgrade-from-04-to-05) with the target CLI.
Require both release lines. Preview offline and bind approval to the scanned inputs and proposed edits.
A token lets the author repeat the command without a saved plan that could contain source or become stale.
A fresh scan costs time, but the CLI can refuse the entire edit if the inputs differ.
Keep the formatter separate so the diff shows only the edits the author saw.

Assume that the selected folders contain the source that defines the names in use.
The CLI can check a rename against the generated API in memory.
A text replacement could also change unrelated names. Leave uncertain references and rejection policy to the author.

A restore can access the network and a build can run project code.
Keep both outside the migration. The host build can find uses that depend on external assemblies or build settings.
Only a separate verification run and [comparison](0111-compare-evidence-by-the-claim.md) can tell the author which checks failed or lost evidence.
Never update the expected answers or accept a baseline as part of an upgrade.
