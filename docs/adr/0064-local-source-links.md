---
status: accepted
date: 2026-12-17
---

# ADR-0064. Resolve source files from the project that owns them

## Context

A reader can open the documentation offline and follow a rule back to its source (#1816).
The same module can appear in the documentation for one project or for its workspace.

## Decision

Keep the source path relative to the project. Use the project folder in the workspace to resolve that path.
Only link to a file inside the project. Link to the JSON artifact only when the build writes it.
The Trulic website and the standalone release page link to source at the published revision.
The standalone page also links to the JSON at that revision because it travels alone.

## Consequences

An absolute path would expose the local checkout and change the artifact between machines.
A repository URL would require a host and a revision that a local build can lack.
A relative link works while the documentation and source retain their layout.
A copy of the documentation alone has no source files. A local file can change after the build.
Use the source digest to check the revision ([ADR-0061](0061-evidence-for-documented-examples.md)).
