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
Keep `redacts` independent of `propagates`. See [ADR-0135](0135-tag-destinations.md) for what a tag protects.
A promise to block a destination would require an actual check of that destination.
An unsupported restriction must produce a diagnostic because ignoring it could expose data.

A host logs a whole record more often than one field, so the text of a value must protect what it holds.
Write `<redacted>` for each field with a redacting tag in the text of a record, a case or a command, as the text of an alias does.
Keep JSON unchanged, because a caller needs the value that a wire format carries.
When a failed row shows two equal texts, say that a hidden value differs. Never show the value.

Apply the same [disclosure rules](../language-reference.md#9-typed-tags--governance-metadata) to imported helpers inside tag arguments.
Declared tags and the dependencies that protect a result answer different questions.
