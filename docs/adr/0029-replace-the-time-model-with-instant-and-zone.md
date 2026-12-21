---
status: accepted
date: 2026-08-17
---

# ADR-0029. Separate instants, civil time and calendar policy

A payment happens at one instant. Its accounting date depends on a zone.
A timestamp that also exposes a date without a zone would silently choose which ledger receives the payment.

Use `Instant` for a point on the timeline and `LocalDateTime` for a civil label.
A [zone conversion](../language-reference.md#31-primitives) names the rules once, before the author reads individual calendar fields.
The clock and the zone are separate inputs. Knowing the current instant cannot identify the user's zone ([ADR-0022](0022-host-instants-must-carry-their-own-offset.md)).

## Ambiguous times

A clock change can skip a local time or repeat it.
An empty option would lose the distinction. An implicit choice could schedule a job an hour early.
Expose the two rejection kinds when the rule needs to distinguish them.
Let the author choose the earlier or later policy explicitly when that settles the question ([ADR-0045](0045-temporal-rejection-kinds-follow-the-argument.md)).

A zone identifier alone cannot reproduce a decision after a change to the zone database.
Bundle the IANA data and record its version with the verification manifest.
This makes updates a toolchain responsibility and keeps the machine's installed zone rules out of the decision.

## Calendar arithmetic

A window of 90 minutes has a fixed length. A month has no fixed number of ticks.
Use `Duration` for elapsed time and `CalendarDuration` for a calendar shift.

One month after 31 January has no corresponding day in February.
Some contracts require the last day of the month. Others must refuse the shift.
Make clamping explicit. A silent rollover into March would choose yet another business policy.
Apply months before days because a change in order can change the result.
A result outside the host range remains a defect ([ADR-0009](0009-defects-throw-verified-means-defect-free.md)).

## Proof limits

A common numeric representation does not make two time types interchangeable.
For example, the difference between two instants has the range of a duration.
Adding a duration to an instant instead requires a result in the narrower range of instants.
Constrain both inputs and results by their own types, including fields reached through a record.

A local label cannot acquire the meaning of an instant through an implicit host conversion.
The [proof tier](../language-reference.md#692-discharge) can decline a comparison that execution supports when it lacks a faithful model.
