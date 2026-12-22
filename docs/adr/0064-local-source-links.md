---
status: accepted
date: 2026-12-17
---

# ADR-0064. Resolve source links from the project that owns the file

A reader can open a guide offline for one project or for a workspace.
An absolute path would expose the local checkout and change between machines.
A repository URL would require a known host and revision even for a local build.

When [disclosure permits a link](0094-guide-disclosure.md), resolve each source path relative to its project, with the member folder as the base in a workspace.
Keep links inside that project. Link to JSON only when the build supplies it.
A published guide can instead identify the source at the published revision.

Relative links depend on the layout of the source and guide.
A copy of the page alone cannot supply local files, and a local file can change after the build.
Use the source digest to check the revision ([ADR-0061](0061-evidence-for-documented-examples.md)).
