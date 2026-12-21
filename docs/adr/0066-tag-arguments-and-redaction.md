---
status: accepted
date: 2026-12-18
---

# ADR-0066. Separate tag arguments, propagation and redaction

A guide can describe a call in a tag argument.
A .NET attribute needs a constant.
Treating both sites alike would either reject useful descriptions or let an invalid argument reach generated C#.

Resolve each argument in the module that applies the tag.
Require a constant of the declared type where the host attribute needs one.
Dropping the attribute would silently lose metadata.

A value can need protection even when an author wants no check on where it flows.
Keep `redacts` independent of `propagates`. Always protect `@Secret` in the guide.
A promise to block a destination would require an actual check of that destination.
An unsupported restriction must produce a diagnostic because ignoring it could expose data.

Apply the same [disclosure rules](../language-reference.md#9-typed-tags--governance-metadata) to imported helpers inside tag arguments.
Declared tags and the dependencies that protect a result answer different questions.
