---
status: accepted
date: 2026-12-12
---

# ADR-0050. Give each project an explicit boundary

An import can work in a repository-wide compile and fail in the host if each command assumes a different set of files.
Use the [project](../../CONTEXT.md#compiler-and-runtime) as the unit of compilation across the editor, CLI and source generator.
A folder alone cannot identify a dependency or say which declarations cross that boundary.

## References

Require direct references. A transitive import would let a project silently depend on another project's private choice of dependencies.
The .NET project must agree with the Trulic references.
Inferring the latter from MSBuild would tie language analysis to a host build.

Analyze referenced source to resolve names and enforce exported visibility.
This costs more than a metadata lookup, but avoids a separate format for all semantic facts.
Each project owns its own verification, measurements and documentation.
A successful compile of a caller cannot certify its dependencies.

## Workspaces

A workspace coordinates projects and owns no modules.
It can supply shared settings and combine the reports, while each member retains its own references and mutation baseline.
Opening a workspace must give the same answer for a file as opening its member.
A combined guide must preserve which member supplied each result ([ADR-0061](0061-evidence-for-documented-examples.md)).
