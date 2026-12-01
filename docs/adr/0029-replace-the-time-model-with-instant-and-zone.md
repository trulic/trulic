---
status: accepted
date: 2026-08-17
amended: 2026-12-01
---

# Replace the time model with `Instant`, a zoneless `DateTime`, and `Zone`

> **Amendment 2026-10-22 (#1246).** The zoneless type this ADR calls `DateTime`
> is spelled `LocalDateTime` ([ADR-0038](0038-one-spelling-per-built-in.md)).
> Its meaning, host mapping (`System.DateTime`, `Kind.Unspecified`), literal
> forms and rules are unchanged. `DateTime` is now a foreign spelling,
> `TRULIC2159`, whose message names `LocalDateTime` and `Instant`, and
> `trulic compile fix` renames it. The text below keeps the name it was written
> with.

> **Amendment 2026-11-04 (#1309).** A written `forall` binding type shadows a
> same-named parameter. Only an untyped binding inherits the parameter's type.
> This is safe because analysis checks each row argument against its parameter
> slot (`TRULIC2115`), and the encoder applies the same slot rule (#835).

> **Amendment 2026-12-01 (#863).** The argument can rule out every kind at a
> `plus` or `at` call. See [ADR-0045](0045-temporal-rejection-kinds-follow-the-argument.md).

Trulic's time types are a rename of the host's time types (#793). The host set
grew by history. It is not a model of time.

`DateTime` is the clearest fault. [§3.1](../language-reference.md) says the type
is one exact point in time. The name says the type carries a date and a time.
ADR-0022 spends most of its length on that gap. #724, #739, #782 and #783 all
follow from it.

So this ADR does not add a calendar to the present type set. It replaces the
type set.

This ADR records a decision. It does not describe the current tree. The remedy
lands in the pull requests that close #794 to #798. §3.1, §10.5,
`docs/parse-codes.md`, `docs/architecture.md`, `CONTEXT.md` and ADR-0022 gain a
marker here. This ADR rewrites none of them, because the types do not exist yet.

## Decision

**Seven types carry the model. Each name says what the value denotes.**

| Trulic | Denotes | Host |
| :--- | :--- | :--- |
| `Instant` | a point on the universal timeline | `DateTimeOffset`, offset zero |
| `Date` | a calendar day, no zone | `DateOnly` |
| `Time` | a time of day, no zone | `TimeOnly` |
| `DateTime` | a `Date` and a `Time`, no zone | `System.DateTime`, `Kind.Unspecified` |
| `Duration` | exact elapsed time | `TimeSpan` |
| `CalendarDuration` | years, months and days | a `Trulic.Runtime` struct |
| `Zone` | zone rules, from a bundled TZDB | a `Trulic.Runtime` type |

The set separates two pairs that the host merges.

**An instant is not a label.** An instant is a point on the timeline. A
`DateTime` is a human label with no zone. One name serves both today, and
ADR-0022 works around that.

**An exact duration is not a calendar duration.** "90 minutes" is a fixed tick count.
"1 month" is not. The host uses `TimeSpan` for the first. It hangs the second
off `DateTime.AddMonths`, and Trulic copies that today. The split turns "31
January plus 1 month" into a question about `CalendarDuration`. Today it is a
trap inside `+`.

The pair IS the provability split, and that is why there are two types.

| Type | Means | Proof tier |
| :--- | :--- | :--- |
| `Duration` | an exact count of ticks | `IntSort` since #796 — discharges |
| `CalendarDuration` | years, months and days | uninterpreted — refuses |

## "31 January plus one month" is a policy, so it is a member

The split above turns the trap into a question. It does not answer it, and
#798 does.

An operator has room for one answer. This question has more than one, so the
language offers two MEMBERS and no operator.

| Spelling | 31 January shifted by one month | Total |
| :--- | :--- | :--- |
| `a.plus(span)` | `NoSuchDayInMonth` | no |
| `a.plusClamping(span)` | 28 or 29 February | yes |

Reject is the SIGNATURE and constrain is a separately named total member. That
is the same split #797 took for `DateTime.at(zone)` against `.atEarlier` /
`.atLater`, and it is taken here for the same reason: a rule that must not
invent an answer declares the channel, and a rule that states a policy writes
the policy's name down.

**Roll-over to 1 March is not offered.** No measured rule wants it. An
anniversary, a notice period and a billing date each want the last day of the
short month or an outright refusal. A third answer adds no case anybody asked
for, and it makes every caller choose between two answers they do not already
understand, on a question they reached by accident.

**The channel is `CalendarShiftFault` and the kind is `NoSuchDayInMonth`.**
`rejects` names one type, and that type is the CHANNEL whose variants are the
kinds — the shape #797 landed for `DaylightSavingFault`. Naming the channel
after its single kind would make a `match` arm read
`NoSuchDayInMonth.NoSuchDayInMonth`, and it would spend the room a second kind
would need.

**A date the host cannot represent is a defect, not a kind.** It throws, as an
out-of-range `Instant + Duration` does (ADR-0009). Making it a rejection would
classify one overflow as a business outcome while every sibling stays a defect.

**Months apply before days**, and the order is stated because it is
observable: 31 January plus one month less one day is 27 February in a common
year under this order and 28 February under days-first, which moves to 30
January first and so leaves the month shift a day to spare. One day, on the
boundary a notice period is defined by.

**The shift applies to both ZONELESS labels.** A `Date` and a `DateTime` each
carry a calendar, and a span carries no time of day, so the compound label's
time rides along untouched. An `Instant` is a point on the timeline and takes
no calendar span at all.

`a.calendarDurationUntil(b)` is the inverse of `plusClamping` over a `Date`,
and the round trip is a swept law rather than a sentence. Over a `DateTime` it
lands on the argument's DATE wearing the receiver's clock: the span is measured
from the two dates and the shift keeps the receiver's time, so the two compose
to the identity only where there is no clock to keep. It is NOT the inverse of
`plus` on either receiver: the span from 31 January to 28 February is one month,
and one month from 31 January names no date.

## Why the rename

`DateTime` denotes an instant, and the name says otherwise. An author who reads
`DateTime` believes the value carries a date. #724, #739, #782 and #783 each
start from that belief.

A source-compatible fix does not exist. Every compatible option keeps a name
that lies. So the rename is the fix.

## Why `Instant` and a zoneless `DateTime`

Prior art does not agree on a name for the zoneless compound.

| Library | Zoneless day and time | Timeline point |
| :--- | :--- | :--- |
| Joda-Time, java.time, Noda Time | `LocalDateTime` | `Instant` |
| Temporal | `PlainDateTime` | `Instant` |
| chrono | `NaiveDateTime` | — |
| jiff | `civil::DateTime` | `Timestamp` |
| Abseil | `CivilSecond` | `Time` |
| C++20 `<chrono>` | `local_time` | `sys_time` |

Trulic needs none of these words. `Date` and `Time` are zoneless already. So the
compound is `DateTime` — a `Date` and a `Time`. `Instant` takes the timeline
role. Each name then says what it means.

`Local` is refused outright. `DateTimeKind.Local` names the machine zone, and
ADR-0022 bans that zone. A Trulic `LocalDateTime` beside a host `Kind.Local` in
one file would mislead every reader.

## Two conversions carry the design

**Down to a label is total.** `Instant.in(Zone)` always gives a `DateTime`.

```trulic ignore
pure InDeletionWindow(at: Instant, zone: Zone): Boolean {
  let local = at.in(zone);
  return local.Date.DayOfWeek == DayOfWeek.Sunday
      && local.Time >= Time("02:00");
}
```

The zone appears one time for each rule. It does not appear one time for each
component. `Date.Year`, `Date.Month`, `Date.Day` and `Date.DayOfWeek` take no
zone, because a `Date` carries a calendar label already.

`.in` costs one grammar change. `in` lexes to `TokenKind.In` today, and no
parser rule reads that kind. `Parser.ParseMemberName` admits four keyword names
after a dot: `Map`, `Some`, `Exists` and `Forall`. So `.in(zone)` needs
`TokenKind.In` in that same allowlist. `SemanticTokensHandler` also reads
`TokenKind.In`, as a keyword. So `.in(zone)` would colour as a keyword, not as
a member. #795 carries both changes.

**Up to the timeline rejects.** `DateTime.at(Zone)` declares two rejection
kinds, and a rule that converts upward declares the same two.

```trulic ignore
pure StartOfBillingDay(local: DateTime, zone: Zone): Instant
  rejects DaylightSavingFault
```

`rejects` names one type, so the two kinds are the closed variant set of one
built-in error union — `DaylightSavingFault`, available everywhere without an
import, exactly as `ExternFault` is. #797 landed it that way.

A civil time inside a spring-forward gap never happened. A civil time inside an
autumn overlap happened two times. `.atEarlier(zone)` and `.atLater(zone)` stay
total for an author who states a policy.

## Why a rejection is stronger than an option value

Prior art returns an option value, or it takes a disambiguation flag. A caller
can ignore that value. A test suite need never exercise it.

Trulic makes the demonstration mandatory. Contract Rejection Obligations force a
`verify` row for each declared rejection kind
([design-philosophy §5](../design-philosophy.md), *Logic Completeness via
Contract-Based Verification Obligations*). A function that declares
`rejects AmbiguousByDaylightSaving` cannot ship without a row that produces it.
The author must write down a real overlap instant. The author must also write
down the expected answer. That is the decision, and the build enforces it
([language-reference §6.6.1](../language-reference.md) — `TRULIC3002`, which no
project config can switch off).

Two more facts follow from the language, and a library gives neither.

**The clock is unreachable by construction.** A `pure` function cannot reach
`Moment` at all (ADR-0011). "This rule does not depend on now" is a
compiler-checked fact.

**The zone is unreachable by construction.** A `Zone` arrives as a parameter, so
the compiler proves the zone did not come from the machine. The signature also
renders into the doc artifact. A business reader then sees which zone
"Sunday 02:00" means.

## The SMT sort split

**The `Result` column speaks for the PROOF tier only.** Whether a program is
legal at all is [§3.1](../language-reference.md)'s answer, and the two are not
the same: ordering two `DateTime` values is legal and compiles, and refuses
here. #793 settled that, and the table below says which tier each row means so
the two cannot be read as disagreeing again.

| Name | SMT sort | Unit | At the proof tier |
| :--- | :--- | :--- | :--- |
| `Instant` | `IntSort` | ticks from the epoch | timeline arithmetic discharges |
| `Duration` | `IntSort` | ticks | timeline arithmetic discharges |
| `Date` | `IntSort` | days from the epoch day | day counting discharges |
| `Time` | `IntSort` | ticks from midnight | comparison discharges |
| `DateTime` | `Uninterpreted` | — | equality holds; arithmetic and ordering refuse |
| `CalendarDuration` | `Uninterpreted` | — | month work refuses |
| `Zone` | `Uninterpreted` | — | zone work refuses |

**`DateTime + Duration` is refused, and the two rows above do not disagree about
it.** The `Duration` row promises that TIMELINE arithmetic discharges, and a
`DateTime` is not on the timeline — `SmtTypeMapping.IsTimelineName` names four
types and that is not one of them, because #831 took it off for the reason the
next section gives. So the pair is not timeline arithmetic and the promise does
not reach it, while the `DateTime` row says plainly that arithmetic refuses.
TRULIC2107 refusing it at analysis is the same answer one tier earlier.

The refusal is also the right answer on its own terms. `System.DateTime` does
define `+ TimeSpan`, and what it computes is a label shifted by a tick count as
if the label were a point on the timeline — which is exactly the trap *An exact
duration is not a calendar duration* names above. An author who wants a shifted
moment writes `.at(zone)` first and adds to the `Instant`; an author who wants
"the same time next month" wants a `CalendarDuration` (#798).

One tick is 100 nanoseconds. The epoch is `1970-01-01T00:00:00Z`, and the epoch
day is `1970-01-01`.

A `DateTime` is a `Date` and a `Time`, and both take `IntSort`. So an earlier
revision gave the compound `IntSort` too, counting ticks from the epoch day.
That was wrong, and #831 reverted it.

The count is not the value. C# converts a `System.DateTime` to a
`DateTimeOffset` implicitly, and that conversion reads `TimeZoneInfo.Local`. So
it shifts the ticks by the machine offset, and it throws at the top of the
range. A `DateTime` on `IntSort` therefore shares a tick line with `Instant`
that the host does not honour. A proof that mixed the two reported `Verified`
under `TZ=UTC`, and its own `verify` row failed under `TZ=Asia/Tokyo`.

The conversion is also the one this ADR already says must take a `Zone` and may
reject — see *Up to the timeline rejects* above, and ADR-0022 on the machine
zone. Nothing refuses a `DateTime` in an `Instant` position yet, so the SMT tier
declines the whole name until a rule does.

The name still carries an uninterpreted sort, so EQUALITY over it discharges. A
`System.DateTime` compared with another is `System.DateTime.Equals`, and no
offset conversion runs. Z3's `=` over two elements of one uninterpreted sort
says exactly that. Arithmetic and ordering are what refuse, and each names the
type rather than a solver sort.

Timeline arithmetic is linear integer arithmetic, so it discharges. Civil
conversion and zone conversion are not linear integer arithmetic, so they
refuse. The refusal follows [design-philosophy §6](../design-philosophy.md),
*Refuse Rather Than Pretend*.

`SmtEncodingPolicy.trulic` holds the mapping. #796 landed five `IntSort` rows
there, and #831 took `DateTime` back off. `CalendarDuration`, `Zone` and
`DateTime` fall to the default arm.

The encoder also assumes each timeline input inside its host range, and it uses
the same table on both sides of the discharge.

On the input side the range restricts the quantified domain. Without it a
difference of two dates reads as an overflow no run can reach, and the
defect-freedom side-condition refuses the obligation (ADR-0009). The goal side
takes the same assumption, and defect-freedom then inherits it from there. A
claim true of every `Date` must not fail on a day number ten thousand years
before `DateOnly.MinValue`.

The footing is the host type's representation. No `DateOnly`, `TimeOnly`,
`System.DateTime` or `DateTimeOffset` value lies outside the asserted range.
That fact alone carries the bound. Every emitted member also normalises an
`Instant` parameter with `ToUniversalTime()` on entry (ADR-0022). So the
encoded ticks are UTC ticks.
ADR-0008 keeps `Integer` over ℤ, and that stays. An out-of-width `Integer`
throws at run time, so it is a reachable defect the checked-overflow contract
reconciles. An out-of-range `Date` is a value the host cannot represent.

The range is asserted on the quantified inputs only, and never on a derived
term. A timeline literal is a second anchor: it encodes to the whole number its
unit gives, read by the runtime's own boundary parser, so a `where` clause can
state a concrete bound (#828). The literal carries no type of its own, so the
count comes from the position — a parameter slot, a sibling operand, or a
declared return. A text the literal rule refuses reaches no count: the emitted
instant parse is lenient and would invent the zone the text omits, and a proof
row is not a position analysis walks.

A `forall` binding takes the range of its written type. Only an untyped binding
inherits the range of a same-named parameter; an untyped binding with no match
takes the type inferred from its uses.

The SLOT decides. A row writes an expression into each parameter position, and
that position owns the type. Analysis reports `TRULIC2115` when the value cannot
fill the slot, and the encoder repeats the slot rule before it uses the value
(#835). Emitted `verify` rows also retain the host compiler's type check.

The test is the NAME, not the range. Two timeline names may carry one range and
still differ in the arithmetic table, so a row whose expression NAMES a
different timeline type from its slot is REFUSED. So is one the encoder cannot
type at all. Two names off the timeline still meet.

There is NO exception. An earlier revision exempted `{Instant, DateTime}`,
reasoning that C# converts the pair implicitly and converts no other. That read
"the host compiles it" as "the host preserves it", and the section above says
why it does not. The exemption is gone, and so is the `IntSort` row that made
the pair reachable.

Every disagreement between two timeline names is refused, at a slot, at a
comparison, and where an `if` merges its two branches. An `if` whose branches
have NO common sort refuses as well, naming the two types, rather than letting
the solver report incompatible sorts. Two arithmetic branches always have one:
Z3 coerces an `Int` to a `Real` exactly, and the emitted C# widens the `long` to
a `decimal` exactly, so an `Integer` beside a `Decimal` still discharges.

A timeline FIELD is not a quantified input. It is an uninterpreted projection,
so it takes the same range as a domain axiom.

On the obligation side the range is what a timeline result is checked against.
An `Instant` holds about 34 times less than an `Int64`, and `checked` does not
reach `DateTimeOffset.op_Addition`. So an unbounded `Instant + Duration` must
refuse. The obligation reads the RESULT type, from the same table
`TemporalArithmeticAnalyzer` reads. `Instant - Instant` therefore keeps the
whole `Int64` range, because a `Duration` really does span it.

The timeline travels with the encoded term, so every node that builds a term
must carry it. A conditional does, and a callee whose body is an `if` inlines to
that same conditional. `TemporalDomainTests` crosses the feed against the bound,
so a node that drops the timeline fails there.

## The zone data is bundled and versioned

Purity closes the ambient-zone hole. It does not close the data-version hole.
Two machines with different zone data disagree, and both rules stay pure.

The host reads zone data from the operating system. It also uses a different
identifier set on each platform. So Trulic bundles a TZDB, versions it, and
records the version in the verification manifest. A discharged proof then names
the data it was discharged against.

ADR-0026 accepted the host Unicode tables for NFC. That acceptance does not
transfer here. A case-mapping difference changes a grouping key in appearance
only. A zone-data difference changes which day a payment falls on.

## Withdrawn by this decision

- **`ZonedDate`.** §3.1 maps it to `DateTimeOffset`, and `docs/architecture.md`
  lists it as a compiler intrinsic. The language carries no zone and offers no
  operation on it. `SymbolTable.BuiltInTypeNames` does not hold the name either,
  so no module resolves a field of that type. It is a guarantee the language does
  not keep.
- **§10.5 `BusinessCalendar`, and Nager.Date as its backing.** Holidays are
  domain data, not language. A host supplies a holiday calendar as a `List`.
  ADR-0015 draws the same boundary: the stdlib holds only what an adopter cannot
  author. An adopter's holidays are never the library's.
- **Noda Time as a swappable backend (#24).** The ABI is the design. Trulic
  takes the bundled-data answer and the strictness answer. It does not take the
  backend.

## Consequences

- The change breaks the language surface, the host ABI, and every committed
  sample. Trulic is before 1.0, and the model is wrong at the root. So the break
  is accepted, and no tier ships a compatibility shim.
- Each tier adds a BREAKING entry under `[Unreleased]` in `CHANGELOG.md`. Each
  tier also adds a migration note to the usage guide.
- §3.1, §10.5, `docs/parse-codes.md`, `docs/architecture.md`, `CONTEXT.md` and
  ADR-0022 carry a marker to this ADR. The pull requests that change the
  behaviour rewrite them.
- `.in(zone)` needs one grammar change, stated above. #795 carries it.
- `MissingTimeZone` narrows to `Instant`. A zoneless `DateTime` field takes a
  host `Kind.Unspecified` value, so the boundary accepts that value. ADR-0022
  refuses that value at the instant field alone. A `Date` field and a `Time`
  field always accepted every `Kind`, and they keep doing so. So the narrowing
  removes one refusal. #794 measured this and corrected the sentence.
- ADR-0022 keeps its ingress rules. This ADR supersedes its projection rule and
  its `DateTime` naming.
- The CI zone matrix in ADR-0022 keeps running. It gains no machine with an
  older TZDB: #795 measured that the runtime cannot reach host zone data at
  all, and `ZoneDataProvenanceTests` states that as an IL fact over the whole
  assembly. A second runner samples one alternative; the IL walk closes the
  question.
- #782 gains a test that asserts discharge for `Instant` and `Duration`
  arithmetic.
- A new probe pins a daylight-saving gap and an overlap, in both directions.
- `probes/739-untyped-member-access-reads-machine/` is rejected with
  `TRULIC2123`. It does not move silently.
- `CalendarDuration` and `Zone` live in `Trulic.Runtime`, which targets
  netstandard2.0. Both must compile there, and the bundled TZDB must load there
  (ADR-0018).
- The tiers land in #794, #795, #796, #797 and #798, in that order.
- `CalendarDuration` gains a `TypeMappingPolicy.CsType` row, because it is a
  parameter type in emitted C#. That puts it on `CommonEmitter.HostMappedScalarNames`,
  which is the derived operand axis of both grid oracles, so both counts move.
  `DaylightSavingFault` took no such row and moved neither.

## Related

- **ADR-0022** — host instants must carry their own offset. Its ingress rules
  stay. Its projection rule and its `DateTime` naming are superseded in part
  here.
- **ADR-0026** — case mapping with an explicit locale. `Zone` mirrors the
  `Locale` precedent: the caller names the value, and the machine never supplies
  it. The host-table acceptance does not transfer.
- **ADR-0011** — capabilities are required host-supplied parameters. `Moment`
  stays unreachable from a `pure` function through that rule.
- **ADR-0007** — no floating-point types. It keeps the numeric surface narrow,
  so proofs discharge. The sort split above applies that rule to time.
- **ADR-0015** — the stdlib boundary. It withdraws `BusinessCalendar`.
- **ADR-0018** — the checked-in stage-0 snapshot. It bounds what the runtime
  types may use.
- **#783** — the measurement behind this decision. It counted 394 occurrences
  across 10 of 57 rule files, in one brownfield .NET adoption.
- **#782** — the proof question. The sort split above answers it.
- **#739** — closed. `TRULIC2123` refuses a member outside the declared Trulic
  surface for every receiver type.
