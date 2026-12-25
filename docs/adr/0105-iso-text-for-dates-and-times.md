---
status: accepted
date: 2026-12-25
---

# ADR-0105. Read dates and times from ISO 8601 text only

.NET reads many texts as a date, and it fills a missing part from the clock.
`January 2` became a day of the current year, so a `verify` row could pass in one year and fail in the next.
`01/02/2026` became January 2, also for a host in a country that means February 1.
The compiler could not call the same parse as the generated code, so `Date("09:30")` compiled and then threw at run time.

Accept one closed set of texts for a [`Date` and a `Time`](../language-reference.md#31-primitives), in source and at each generated entry.
The set is the ISO 8601 extended format, which .NET, JSON serializers, browsers and databases write by default.
One set for both places means that an author can write each text that a host can pass.
The boundary already reads an instant in this way ([ADR-0022](0022-host-instants-must-carry-their-own-offset.md)).

We considered the parse of .NET with only the invariant culture.
It keeps the dependency on the clock, and it still guesses the order of a day and a month.
We considered a strict rule for source and the .NET parse for a host.
A guess at the boundary is the worse of the two, because no one sees it before the wrong day is in the domain.

A host that receives another format must convert it before it calls the generated parser.
The host knows the country and the source of the text, and Trulic does not.
