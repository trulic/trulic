---
status: accepted
date: 2026-08-13
---

# Host instants must carry their own offset

Trulic's `DateTime` is a strict UTC point in time ([§3.1](../language-reference.md)).
It maps to `System.DateTimeOffset`. The generated boundary parser also accepts a
host `System.DateTime`, and C#'s implicit conversion supplies the missing offset
from the machine's local time zone (#724). The same instant then gets a
different value on a different machine. This ADR records the acceptance rule
that replaces that conversion. It also records why the rule refuses a value
instead of repairing it.

## Decision

**The offset comes from the value. Never from the machine.**

One rule governs every site where a host value or a text becomes a Trulic
instant:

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
| `Date` / `Time` | from a `DateTimeOffset` | read the UTC component |

A boundary refusal reports the parse code `MissingTimeZone`. A refused literal
reports a band-2 diagnostic.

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
same defaulting rule, so a literal in a `verify` row also moved with the machine.
That is the worse half of the defect: the tool that promises a machine-independent
answer produced a machine-dependent one.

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
  value carries it. Normalization to UTC loses nothing and makes "the stored
  offset is `Zero`" a real invariant.

## Consequences

- A brownfield .NET host reads `System.DateTime` from EF Core, Dapper, or
  `System.Text.Json` as `Kind.Unspecified`. Every such seam needs one call to
  `DateTime.SpecifyKind(value, DateTimeKind.Utc)`. This is the adoption cost, and
  it is accepted deliberately.
- `default(DateTime)` is `Kind.Unspecified`. It refuses, so it no longer throws
  `ArgumentOutOfRangeException` from the boundary. The crash in #724 closes as a
  consequence of the rule, not as separate work.
- The change is breaking for hosts, and the `[Unreleased]` CHANGELOG entry says
  so.
- A CI matrix axis runs the emit-and-execute suite under `UTC`,
  `Pacific/Kiritimati` (+14), and `Pacific/Midway` (−11). The axis crosses every
  present and future date test. `+14` is the offset that made `default(DateTime)`
  underflow.

## Related

- **#724** — the reported defect and its four sites.
- **#471** — culture determinism, closed. The same class of defect on the locale
  axis. It chose invariant parsing over refusal, because a culture-sensitive
  format still denotes one value; a zone-less instant denotes none.
- **#351** — owns `ParserEmitter` and `ParseResult`.
- **ADR-0011** — capabilities are required host-supplied inputs, never ambient.
  `Moment` inherits this rule through that boundary.
- **ADR-0007** — floating-point lives at the boundary only. The same posture:
  the boundary validates into an exact domain type, and never launders a value
  into one.
