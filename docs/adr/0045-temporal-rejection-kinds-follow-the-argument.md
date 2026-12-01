---
status: accepted
date: 2026-12-01
---

# Temporal rejection kinds follow the argument

`day.plus(CalendarDuration.Days(1))` and `local.at(Zone.Utc)` need no `rejects`
clause or rejection row. This amends [ADR-0029](0029-replace-the-time-model-with-instant-and-zone.md).

The constructor rules in [§3.1](../language-reference.md#31-primitives) determine
the kinds before verification. An immutable `let` preserves the decision.
Parameters, fields and calls that return a value keep the built-in's channel.
Named zones keep their channel across changes to the bundled zone data.

The emitted call uses the original built-in and reads its successful result.
An unexpected rejection throws a defect. The compiler rejects a handling arm
for a kind the call rules out. TRULIC3003 makes every dead contract member an
error by default. Keeping a dead member would leave callers with an obligation
they cannot meet.

The solver runs after typing. Its inference cannot settle whether a call needs
a clause for `dotnet build`. A separate policy member would require the author
to choose a fallback for a case the constructor already rules out.
