---
status: accepted
date: 2026-08-13
---

# Host instants must carry their own offset

Trulic's `DateTime` is a strict UTC point in time ([§3.1](../language-reference.md)).
It maps to `System.DateTimeOffset`. The generated boundary parser also accepts a
host `System.DateTime`. C#'s implicit conversion then supplies the missing
offset from the machine's local time zone (#724). The same instant gets a
different value on a different machine. This ADR records the acceptance rule
that replaces that conversion. It also records why the rule refuses a value
instead of repairing it.

This ADR records a decision. It does not describe the current tree. The remedy
lands in the pull requests that close #724. Each rule below names the surface
that will carry it.

## Decision

**The offset comes from the value. Never from the machine.**

One rule governs every site where a host value or a text becomes a Trulic
instant. It fixes where the offset comes from. It does not fix how an instant
projects onto a `Date` or a `Time`, which the next section states separately.

| Site | Input | Result |
| :--- | :--- | :--- |
| Boundary parser | `DateTimeOffset`, any offset | accept, normalize to UTC |
| Boundary parser | `DateTime` with `Kind.Utc` | accept |
| Boundary parser | `DateTime` with `Kind.Unspecified` | refuse |
| Boundary parser | `DateTime` with `Kind.Local` | refuse |
| Boundary parser | text with `Z` or an offset | accept |
| Boundary parser | text without an offset | refuse |
| Trulic source | literal with `Z` or an offset | compiles |
| Trulic source | literal without an offset | compile error |

### The projection rule is separate

`Date` and `Time` taken from a `DateTimeOffset` read the **UTC** component.

This does **not** follow from the rule above, and the ADR must not claim that it
does. Both the civil component and the UTC component come from the value, so
neither reads the machine. The rule above cannot choose between them. For
`2026-01-01T01:00+14:00` the civil date is `2026-01-01` and the UTC date is
`2025-12-31`.

It is a separate policy choice, made for a separate reason. An author who
declares a `Date` field and supplies an instant has asked for a projection. UTC
is the only zone the domain knows, because the domain models no other. Any
other choice would need a zone the language does not carry.

This changes behaviour. The parser reads the civil component today
(`ParserEmitter.cs:1041` and `:1051`).

A boundary refusal reports the parse code `MissingTimeZone`. That code is new.
The implementation adds it to `docs/parse-codes.md`, to the `Code` pattern in
`docs/spec/parse-result.schema.json`, and to that spec's CHANGELOG. A refused
literal reports a new band-2 diagnostic.

The refusal is a soundness floor. `trulic.json` cannot lower it. A configuration
key here would change the instant a verified rule computes.

## Why refusal, and not repair

The alternative reads `Kind.Unspecified` as UTC and converts `Kind.Local` with
`ToUniversalTime()`. That result is machine-independent, and it keeps every EF
Core and Dapper host working on day one. It was the recommended remedy in #724.

It is still the wrong answer, for one reason:
[design-philosophy §6](../design-philosophy.md), *Refuse Rather Than Pretend*.

The text `"42"` denotes the number 42. A coercion **reads** that information.
`Kind.Unspecified` denotes *no zone*. A repair **adds** information the value
never carried. The two are different operations, and only the first is a
coercion.

The practical case follows the principle. A host seam that drops the `Kind` is
wrong for every value it ever produces. A repair makes each of those values look
correct, so the seam is never found. A refusal names the seam on the first test
run.

## Why the language refuses a literal too

A `DateTime` literal is text in a `.trulic` file. The emitter parsed it with the
same defaulting rule. A literal in a `verify` row therefore moved with the
machine. That is the worse half of the defect. The tool that promises a
machine-independent answer produced a machine-dependent one.

Every literal in `examples/`, `probes/`, `stdlib/`, and `docs/` already carries
`Z`. Strictness costs nothing here, so the language takes it.

## Boundaries

- **The direct call path is not a parser path.** A host calls a generated `pure`
  function and passes a `System.DateTime`. C#'s implicit operator runs in host
  code. No generated code observes it. An analyzer ships with the source
  generator and refuses that conversion at a generated call site. The analyzer
  runs in the host's compilation, so it reports the mistake where the mistake is.

- **One host shape keeps the gap.** A host that consumes checked-in
  `compile emit` output references no analyzer. That host gets the boundary rule
  and no compile-time cover. Closing the gap needs a host type that admits no
  implicit conversion, which breaks the Runtime ABI. This ADR does not take that
  cost.

- **`Moment` needs no special case.** The capability lowers to a host-supplied
  `DateTimeOffset` parameter. A capability argument is a generated call site, so
  the analyzer's rule already covers it.

- **`Date` and `Time` from a `System.DateTime` stay legal under every `Kind`.**
  `DateOnly.FromDateTime` applies no offset, so the answer comes from the value
  alone. The rule condemns no value here, and strictness would over-fire.

- **A non-zero offset is legal input.** `+02:00` names an exact instant, and the
  value carries it. The boundary parser normalizes it to UTC, which loses
  nothing.

- **The zero-offset invariant is not global, and this ADR does not claim it is.**
  Only a value the boundary parser produced carries offset `Zero`. Three paths
  bypass the parser. Each keeps the offset the caller supplied. They are a
  direct call to a generated function, a `Moment` capability argument, and a
  source literal that spells an offset.

  The rule still holds on all three, because each takes the offset from the
  value and not from the machine. The **instant** is therefore correct and
  machine-independent everywhere, which is what the rule promises.

  The residual offset is invisible to domain logic. Trulic exposes no
  wall-clock accessor on `DateTime`. `.length` is the only built-in scalar
  projection. A module can therefore compare instants and add a `Duration`, and
  nothing else. Both operations are offset-invariant. `DateTimeOffset` equality
  and hashing compare the UTC instant. The residual reaches rendering, and any
  host that reads `.Offset`. It never reaches a domain answer.

## Consequences

- A brownfield .NET host reads `System.DateTime` from EF Core, Dapper, or
  `System.Text.Json` as `Kind.Unspecified`. Every such seam needs one call to
  `DateTime.SpecifyKind(value, DateTimeKind.Utc)`. This is the adoption cost, and
  it is accepted deliberately.
- `default(DateTime)` is `Kind.Unspecified`. It refuses, so it no longer throws
  `ArgumentOutOfRangeException` from the boundary. The crash in #724 closes as a
  consequence of the rule, not as separate work.
- The change is breaking for hosts. The implementation adds a BREAKING entry
  under `[Unreleased]` in `CHANGELOG.md`.
- A CI matrix axis runs the emit-and-execute suite under `UTC`,
  `Pacific/Kiritimati` (+14), and `Pacific/Midway` (−11). The axis crosses every
  present and future date test. `+14` is the offset that made `default(DateTime)`
  underflow.

## Related

- **#724** — the reported defect and its four sites.
- **#471** — culture determinism, closed. The same class of defect on the locale
  axis. It chose invariant parsing over refusal. A culture-sensitive format
  still denotes one value. A zone-less instant denotes none.
- **#351** — owns `ParserEmitter` and `ParseResult`.
- **ADR-0011** — capabilities are required host-supplied inputs, never ambient.
  `Moment` inherits this rule through that boundary.
- **ADR-0007** — floating-point lives at the boundary only. The same posture:
  the boundary validates into an exact domain type, and never launders a value
  into one.
