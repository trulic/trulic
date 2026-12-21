---
status: accepted
date: 2026-08-13
---

# ADR-0022. Require an offset at the boundary of an instant

A host can supply midnight without a zone. Two machines can then convert the same input to different points on the timeline.
Assuming UTC would hide the missing information and could move a payment to the wrong day.

Require an offset or an explicit indication of UTC for an [instant](../language-reference.md#31-primitives).
Normalize the result to UTC at each generated entry so that the original offset cannot change later observations.
Retain local calendar labels as `LocalDateTime` until the rule can name a zone ([ADR-0029](0029-replace-the-time-model-with-instant-and-zone.md)).

A C# conversion can consult the machine zone before generated code receives the value.
The host analyzer must catch that conversion at the call site.
Normalization alone cannot recover the instant the caller meant.
