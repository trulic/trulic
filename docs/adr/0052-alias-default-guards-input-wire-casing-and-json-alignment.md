---
status: accepted
date: 2026-12-15
---

# ADR-0052. Check host inputs before a domain predicate can read them

A host can pass null to a check that expects text or create a zero-initialized alias without its constructor.
A null dereference would conceal the missing field. An unchecked zero could bypass the rule entirely.

Check missing values first. Determine whether the default satisfies the alias when possible.
A valid zero needs no extra state. Otherwise guard reads of an uninitialized value, even if the compiler cannot decide the check.
Keep diagnostic display safe for that value.
Use generated metadata for host diagnostics so a referenced library receives the same protection as source in the caller's project.

## Partial input

An unfinished form can have errors in fields the user supplied and still need to retain the other fields.
Keep the input and its errors together.
A partial check can establish only that the supplied fields pass.
A [full parse](../language-reference.md#46-typed-net-calls) must still check required fields and the whole record before the rule runs ([ADR-0074](0074-dotnet-caller-contract.md)).

## JSON

Use the record's boundary parser for JSON.
A converter on each property cannot enforce a relationship between fields or a restriction on creation ([ADR-0053](0053-domain-governance-explicit-restoration-and-living-docs.md)).
Reject ambiguous field names under the selected wire casing and preserve the path of a nested error.
Otherwise the caller may know that a value failed without knowing which input to correct.
Give an error the form of a union. A record can keep the error that stopped it, and the serializer's own form
of an error dropped the case and its fields without a warning, so the record could not be read again.
