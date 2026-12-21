---
status: accepted
date: 2026-12-15
---

# ADR-0054. Preserve closed cases for C# callers

A C# caller can handle every case of a Trulic union.
If the host requires a catch-all arm, that arm can silently absorb a case added later.
An open class hierarchy would also admit cases the domain never declared.

Use C# 15 closed hierarchies for named unions, errors, transition commands and rejection unions.
A host switch can then expose a missing case when the domain changes.
A governed union must also avoid a copy constructor that bypasses creation ([ADR-0053](0053-domain-governance-explicit-restoration-and-living-docs.md)).
Keep type-case wrappers where a different representation could change default values, conversions, equality or JSON.

Require the .NET 11 SDK and a compatible consumer at build time.
A warning alone can leave a host without generated code.
Two emission modes would give older callers weaker checks behind the same Trulic declaration.
The compiler components that Roslyn loads still need a compatible analyzer target.

The host language permits extensions inside the declaring assembly.
[ADR-0058](0058-standalone-domain-library-boundary.md) explains why that assembly needs its own boundary.
