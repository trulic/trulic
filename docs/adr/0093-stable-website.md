---
status: accepted
date: 2026-12-22
---

# ADR-0093. Match website claims to the stable release

An author who follows the default installation steps expects to reproduce the examples on the same page.
The [release channels](0089-release-channels.md) let authors try newer features separately.

Keep the [website](../../CONTRIBUTING.md#website) accurate for the latest stable release. Give experimental builds a separate invitation.
This assumes most visitors want the default installation and that authors who try experimental builds can use the development guide.

A language topic can explain a feature that the stable compiler already supports before the [offline guide](0115-the-language-guide-ships-in-the-cli.md) includes it.
Publish the reviewed guides together for that release. Later development edits can assume new syntax or commands, even when the examples still compile.
Keep the reviewed revision until the next approved update or release. Check its examples with the stable compiler.
Show a topic as available offline only when that CLI lists it.

Publication of the development build could advertise features that the default installation lacks.
A freeze between releases would delay corrections to the site.
Check independent edits against both builds. After both checks pass on the development branch, publish the stable site from that run.
This removes a manual step and ensures that readers get the exact site that passed the checks.
A reviewer must still check claims that no example exercises.
