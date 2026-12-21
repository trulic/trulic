---
status: accepted
date: 2026-12-15
---

# ADR-0058. Keep the domain library separate from host code by default

An external caller cannot extend a closed union. Code in the same assembly can.
A handwritten file or another source generator could therefore add a case or reach an internal constructor behind a rule ([ADR-0054](0054-net11-csharp15-closed-hierarchies.md)).
A host analyzer alone cannot enforce the boundary because a project can disable it.

Default each [project](0050-projects-references-and-workspaces.md) to a standalone domain library.
Limit that assembly to the generated domain, necessary SDK support and declared extern implementations.
Check the actual compiler inputs. A directory scan alone misses linked files, additional generators and friend access.
A workspace has no assembly of its own, so the layout belongs to each member.

## The extern exception

The library must supply an extern body ([ADR-0005](0005-extern-host-implemented-not-host-callable.md)).
Restrict the file to the implementation and its private support.
The file must stay within the declaring directory even through links.
Conditional declarations could let verification run one body while the host ships another.
Check the declarations in both builds. The verification step separately checks the operations the body uses.

## Limits

An explicit in-host layout permits incremental adoption at the cost of assembly isolation.
It retains the public construction rules and extern restrictions.
These protections cover ordinary project inputs. An author who controls the build can also change the project rules.
