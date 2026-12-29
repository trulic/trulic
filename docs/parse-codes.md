# Parse Error Codes

The `Code` field of a `ParseError` (see `docs/spec/parse-result.schema.json`)
is a stable contract between the boundary parsers and their hosts. These are
**not** `TRULIC` diagnostic codes — they never appear in compiler output — but
they carry the same stability guarantee: a host pattern-matches on `Code`, so a
code's meaning never changes and a code is never reused for a different failure.

`Message` is not part of this contract. It is rendered English that may change
between versions; `Code` is the handle to branch on.

## Standard vocabulary

| Code | Meaning |
|---|---|
| `MissingRequired` | A required field is absent from the input. |
| `InvalidFormat` | A value is present but is not the expected primitive shape (e.g. a string where a number was expected, an unparseable date, or a `Duration` text outside the two accepted spellings — see below). |
| `MissingTimeZone` | An `Instant` value is well-formed and the zone is the one part it does not carry, so it names no instant and supplying the zone is enough: a host `System.DateTime` with `Kind.Unspecified` or `Kind.Local`, or a text giving a date and a time of day but no `Z` and no offset (#724). A text with no time of day is `InvalidFormat`. This code belongs to `Instant` alone (ADR-0029). A zoneless `LocalDateTime` field ACCEPTS the same host value, because that is the value shape it denotes. |
| `OutOfRange` | A value is present and well-formed but outside the type's `check`-defined range. |
| `InvalidLength` | A string or list length is outside the permitted bounds. |
| `EmptyList` | A required non-empty list is empty. |
| `UnknownUnionTag` | A union discriminator value matches no declared variant. The `Meta.availableTags` payload lists the legal tags. |
| `UnknownEnumValue` | An `enum` value — a string or an integer — matches no member name, declared alias, or discriminant (#353). The `Meta.availableValues` payload lists the member names and aliases; discriminants are not listed, because the string spellings are the wire contract. A string is matched against names and aliases only: `"5"` is `UnknownEnumValue` even when `5` is a declared discriminant, because the integer form is for hosts that carry the number as a number. A non-string, non-integer raw value is `InvalidFormat`. |
| `InvalidInitialState` | Creation input supplies a declared state that does not match the type's declared `init <State>` entry (#1765). Explicit restoration through `DomainRestorer` accepts any declared state that passes current checks (#1766). |
| `CreationNotAllowed` | Creation input targets a governed type whose `transitions` block declares no `init <State>` entry (such as a read-model seed, a union with guarded creation arrows, or a type without `init`) (#1765). Use the declared creation entry or restore persisted state through `DomainRestorer` (#1766). |
| `Invalid<TypeName>` | A typed alias whose dedicated semantics failed — the code matches the alias name (`Email` → `InvalidEmail`, `Url` → `InvalidUrl`). Produced when the alias's `check` rejection kind is named to match. |

## Mapping a `check` to a code

Every `rejects` kind on a `check` predicate maps deterministically and totally
to a code, in this order. The exception of a constructor carries the same code in
`Error.Code`:

1. **Explicit name wins.** If the rejection kind name is a recognized standard
   name from the table above, or — for a constrained alias — matches the
   `Invalid<AliasName>` family, the `Code` is that name.
2. **Rescue-inference** (single-subject checks only — an alias check or a
   shape/entity check that references exactly one field; **never** a cross-field
   check). When the kind name would otherwise fall to `Custom:`, an unambiguous
   predicate shape upgrades it to a standard code:
   - a numeric range comparison on the value (`>=`, `<=`, `>`, `<`, or an `&&`
     of them) → `OutOfRange`;
   - a `.Length` bound → `InvalidLength`, except `Length > 0` / `Length >= 1` on
     a list-typed value → `EmptyList`.
   Ambiguous or compound predicates (e.g. `contains`, membership, regex) are not
   inferred.
3. **Custom fallback.** Otherwise the `Code` is the rejection kind prefixed with
   `Custom:` — e.g. a shape `check … rejects InvalidTotal` (a cross-field
   invariant) produces `Custom:InvalidTotal`.

Because an explicit standard/alias-family name always wins, the author retains
full control of the emitted code by naming the kind; inference only ever
*rescues* a kind that would otherwise be `Custom:`. The `Custom:` prefix keeps
user-declared kinds distinguishable from the standard vocabulary in a single
string field, so a host switches on the prefix without a second `IsCustom` flag.

## Structural vs. check-derived codes

`MissingRequired`, `InvalidFormat`, `MissingTimeZone`, `UnknownUnionTag`,
`UnknownEnumValue`, `InvalidInitialState`, `CreationNotAllowed`, and `EmptyList` are **structural** — the parser emits them from the shape of the
input before any user `check` runs. The remaining codes are **check-derived** —
they come from a `check` predicate's rejection kind via the mapping above. This
split is what makes the mapping total and deterministic: every failure has
exactly one code.

`MissingTimeZone` separates two structural refusals a host must tell apart. An
`Instant` coercion reports `MissingTimeZone` only when the zone is the one
part the value does not supply. A host fixes that case with
`System.DateTime.SpecifyKind(value, DateTimeKind.Utc)`, or by emitting an offset.
Anything else it cannot read is `InvalidFormat`, including a text outside the
accepted instant formats. So the code names the part the host must supply, and
never blames the zone for an unrelated defect. The refusal is a soundness floor,
so no `trulic.json` key lowers it.

`MissingTimeZone` applies to an `Instant` field only
([ADR-0029](adr/0029-replace-the-time-model-with-instant-and-zone.md)). A
zoneless `LocalDateTime` field takes the host `Kind.Unspecified` value, because that
is the value shape it denotes. A text that states a zone is `InvalidFormat`
there. So is a `System.DateTimeOffset`.

The code also promises that its remedy **works**: every text it fires on is an
accepted text with the zone removed, so supplying the zone is enough. A text
carrying no time of day is therefore `InvalidFormat`, not `MissingTimeZone` —
`2026-06-11` and `2026-06-11+02:00` alike name a day rather than a moment, and
`2026-06-11Z` matches no accepted format, so advising a zone there would send a
host to a second refusal.

## `Duration` at the boundary

A `Duration` takes a host `System.TimeSpan`, or text in either spelling §3.1
accepts: an ISO 8601 duration (`P180D`, `PT1H30M`) or .NET `TimeSpan` text
(`180.00:00:00`). Anything else is `InvalidFormat` — including `P1Y` and `P1M`,
which are well-formed ISO 8601 and still name no fixed number of ticks.

`Duration` gets no dedicated code. `InvalidFormat` already means "present, and
not the expected primitive shape", and that is the whole of this refusal: unlike
`MissingTimeZone`, there is no part the host can supply to turn one of these
texts into an accepted one. The boundary and the compiler call ONE method, so a
text a host may pass in is a text an author may write down.

## `Date` and `Time` at the boundary

A `Date` takes text as `yyyy-MM-dd`. A `Time` takes text as `HH:mm` or
`HH:mm:ss`, with up to seven fraction digits. Any other text is `InvalidFormat`,
also one that .NET can read: `01/02/2026` names one day in some countries and
another day in others ([ADR-0105](adr/0105-iso-text-for-dates-and-times.md)).

## `Bytes` at the boundary

A `Bytes` takes a host `byte[]`, a `TrulicBytes` a host already holds, or a
Base64 string. Anything else is `InvalidFormat`.

**The array is COPIED.** A host that keeps its array and writes to it after the
parse does not change the value it built. `Bytes` is an immutable value type
([ADR-0033](adr/0033-bytes-is-an-immutable-value-type.md)), so the boundary is
the one place a host array becomes a value, and it copies there.

`Bytes` has no length cap and gets no dedicated code. A domain that bounds a
byte string states it as an alias `check` on `value.Length`, and that check
maps to `InvalidLength` through the rescue-inference rule above — so
`InvalidLength` appears for a `Bytes` field exactly where the domain asked for
a length, and never because the language chose a limit.

## Relationship to the spec

This vocabulary is locked alongside the `ParseError` / `ParseResult` shape in
`docs/spec/parse-result.schema.json` and versioned in
`docs/spec/parse-result.CHANGELOG.md`. The `Code` pattern in the schema accepts
exactly the names described here.
