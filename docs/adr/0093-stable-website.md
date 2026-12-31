---
status: superseded
date: 2026-12-22
---

# ADR-0093. Match website claims to the stable release

[ADR-0134](0134-match-each-guide-to-its-build.md) supersedes this decision.

An author who follows the default installation steps expects to reproduce the examples on the same page.
The [release channels](0089-release-channels.md) let authors try newer features separately.

Keep the [website](../../CONTRIBUTING.md#website) accurate for the latest stable release. Give experimental builds a separate invitation.
This assumes most visitors want the default installation and that authors who try experimental builds can use the development guide.

Use the same release tag for the website guides and the [offline guide](0115-the-language-guide-ships-in-the-cli.md).
A new example can compile on an older release even when the prose describes a command that the release lacks.
A separate guide revision would let readers and coding agents receive different instructions for the same version.
Keep the development guides on `main`. A [maintenance patch](0089-release-channels.md) can correct both published copies together.

A change to navigation or presentation can ship between releases.
Check the site against both the stable and development builds. Publish the verified stable site from the run on `main`.
A reviewer must still check claims that no example exercises.
