---
status: accepted
date: 2026-12-18
---

# ADR-0068. Keep the rule, its evidence and its source together

A reader who wants to know which fee applies at the boundary may need the rule, a concrete example and the exact code.
Three independent views repeat information and can lose the reader's place.

Give each example one address ([ADR-0063](0063-one-address-for-each-example.md)).
Lead with the rule and let readers open the evidence or declaration in place.
Keep failures visible. A separate system report lets an auditor inspect many declarations together.

## What the guide can explain

Use facts from the same build.
A comparison can establish the ranges in [ADR-0062](0062-conditional-rule-explanations.md).
Only a verified example with a recorded outcome can demonstrate which range it took.
Only a mutation result that identifies an example can credit it with detection.
A type name alone cannot establish a unit, and a change to a condition need not reveal the new result.

Keep host requirements distinct from the capability values of an example.
A verification default does not relieve the host of its obligation ([ADR-0011](0011-capabilities-required-host-supplied.md)).

## Source in the page

A source link can lead to a later revision or a file the reader cannot open.
When the author enables [embedded source](0094-guide-disclosure.md), use declaration tokens from the build. Omit comments and let the reader reveal long verification blocks separately.
Withhold listings when a protected declaration, missing import or syntax error prevents safe disclosure.
This can hide unrelated rules in the same module and its importers.
A narrower policy would require reliable evidence for each disclosed token.
