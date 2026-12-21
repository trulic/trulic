---
status: accepted
date: 2026-08-13
---

# ADR-0020. Compare bytes by content at every depth

Two separately allocated buffers can contain the same bytes.
Host array identity once made an event comparison fail even when each byte matched.
The same discrepancy affected nested records and collection membership.

Give the [byte value](../language-reference.md#101-the-bytes-primitive) its own content equality ([ADR-0033](0033-bytes-is-an-immutable-value-type.md)).
A comparison site then needs no knowledge of the representation of a nested field.
That keeps composition consistent with [declared equality](../language-reference.md#375-equality-under-composition).

Hash the same content so that equal values work as keys in host collections.
This costs work proportional to the length. Render the content in a failure so that a reader can locate the difference.
[ADR-0087](0087-a-payload-holds-pattern-items.md) explains how a row checks the fields it specifies in a rejection or event.
