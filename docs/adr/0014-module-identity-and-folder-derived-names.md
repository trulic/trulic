---
status: accepted
date: 2026-07-15
---

# ADR-0014. A module has one identity across hosts

Two hosts can place the same rule in different C# namespaces.
If that choice changed the module's identity, an application could break imports or lose links to requirements just by moving its generated code.

Use the full dotted [module name](../language-reference.md#2-file-structure--modules) everywhere in the domain.
Keep the host prefix in project configuration ([ADR-0006](0006-emit-namespace-prefix-not-replacement.md)).
Two declarations of the same module remain a conflict even when their hosts use different prefixes.

A project can derive part of a name from folders to avoid repeating a long prefix in every file.
Make that choice explicit because a file move can then change the module's identity.
Keep the declared name as the final part so a reader can still identify the module in source.
