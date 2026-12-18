---
status: accepted
date: 2026-12-18
---

# ADR-0066. Check tag arguments and declare redaction separately

## Context

A return tag could name a module that did not exist (#1813). A call on a
field tag could instead fail in generated C#. The same expression has two
uses. The guide can describe a call, but a .NET attribute needs a constant.

A `blocks` list hid sample values in the guide. It also suggested that the
compiler checked every destination. A tag name or a misspelt capability
could pass without any restriction (#1859).

## Decision

Resolve names in the module that applies the tag, as in a function body.
Keep the existing .NET attributes. At those sites, require a constant of the
declared type and report the error at the argument. Executing a function to
obtain a constant would make a build depend on arbitrary code. Dropping
the attribute would lose metadata. Applying that restriction to every tag
would exclude valid descriptions on return types.

Use the contextual word `redacts` to protect sample values. Keep it
independent of `propagates`. A value can need protection even when the
author wants no flow check. Keep the implicit protection of `@Secret`
from [ADR-0017](0017-spec-honesty-cuts-and-rejections.md).

## Consequences

Reject the old clause and tell the author how to preserve redaction.
Ignoring it could publish protected data. Treating it as a synonym would
leave a false claim about destinations in the source. Authors must review
any reliance on capability restrictions. A future restriction needs a
specific destination and a rule for how to check it.

The guide protects arguments to imported helpers even within tag metadata.
It reports declared tags separately from the dependencies that can hide
a result. Return contracts still check every path in a body and trust the
declared result at an extern boundary. See [§9](../language-reference.md#9-typed-tags--governance-metadata).
