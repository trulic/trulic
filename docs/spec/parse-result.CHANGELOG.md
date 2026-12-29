# Parse-Result Schema Changelog

Changes to the accumulating boundary-parse contract: the `ParseError` /
`ParseResult` shape locked in `docs/spec/parse-result.schema.json`, the path
format, the standard error-code vocabulary (`docs/parse-codes.md`), the
draft-mode semantics, the accumulation order, and the cross-field check
handling. Hosts — whether they hand-write a conforming wrapper or use the
generated `Parse` / `ParseInput` parsers — can rely on the contract for a given
version; anything not listed in the schema or this changelog is not part of the
stable contract.

When the contract changes:

1. Bump the schema version in the `description` of
   `docs/spec/parse-result.schema.json`.
2. Update the schema to describe the new shape.
3. Update `docs/parse-codes.md` if the error-code vocabulary changes.
4. Add an entry below describing what changed and why.

## 0.8 — 2026-12 (current)

### 2026-12 — A constructor gives the code of the parser (#2179)

The exception that the constructor of a shape or an entity throws now carries the code that `Parse` gives for the same check. The codes of `Parse` do not change. **Breaking for hosts that read `Error.Code` from a `RecordValidationException`.**

| Check of a shape or an entity | Before, in the exception | Now |
|---|---|---|
| Of several fields, such as `Low < High rejects Reversed` | `OutOfRange` | `Custom:Reversed` |
| With the length of one field and another field, such as `Names.Length >= Low rejects Short` | `InvalidLength` | `Custom:Short` |
| With the kind `Invalid<Name>` of its own shape, such as `Low < High rejects InvalidRow` | `InvalidRow` | `Custom:InvalidRow`, or the code of the form for a check of one field |

`Invalid<Name>` stays a standard name for a constrained alias.

### 2026-12 — Length codes for the check of a field (#2120)

A check on the length of a field now gives the code that `docs/parse-codes.md` promises. **Breaking for hosts that select by the old code.** A check whose rejection has a standard name keeps that name.

| Check of a shape or an entity | Before | Now |
|---|---|---|
| `Lines.Length > 0` or `Lines.Length >= 1` on a list | `OutOfRange` | `EmptyList` |
| Any other bound, such as `Nick.Length <= 20` | `OutOfRange` | `InvalidLength` |
| `Pin.Length == 4` | `Custom:<Kind>` | `InvalidLength` |
| `Nick.Length >= 2 && Nick.Length <= 20` | `OutOfRange` | `Custom:<Kind>` |

An alias of a list gives `EmptyList` as the list does. A bound with the limit first, such as `1 <= value.Length`, gives the code of the same bound with the length first. The check of a type alias had `Custom:<Kind>` there.

### 2026-12 — Governed creation codes and explicit restoration (#1765, #1766)

Adds two structural error codes for governed types at creation boundaries while keeping `DomainRestorer` on the same structured `ParseResult<T>` contract.

- **`InvalidInitialState` (`#1765`).** Emitted at the governed field path (or union root) when creation input (`Parse`, `Input<T>`, or ordinary `JsonSerializer`) supplies a declared state that differs from the declared `init <State>`. Omitting the governed field supplies `init <State>`; explicit `null` reports `MissingRequired`.
- **`CreationNotAllowed` (`#1765`).** Emitted when creation input targets a governed type with no `init <State>` entry (read-model seeds, unions with guarded `init =>` creation arrows, or governed types without `init`).
- **Explicit restoration (`#1766`).** `DomainRestorer.Restore<T>(raw)` and `JsonSerializer` with `restorer.CreateJsonOptions(...)` require a complete saved state, run all current value checks, accept any declared state recursively across the graph (including unreachable states and types without `init`), and report structured `ParseError`s with preserved redaction and paths. An `Input<T>` read with either serializer options instance still uses creation on `Parse()`.

## 0.7 — 2026-12

### 2026-12 — `Input<T>` and boundary wire-casing (#1761, #1669, #1645)

Replaces `Draft<T>`, `ParseDraft`, and `Draft<T>.Validate()` with `Input<T>` and adds optional `boundary.casing` configuration in `trulic.json`. **Breaking for hosts.**

- **`Input<T>` replaces `Draft<T>`.** `T.ParseInput(raw)`, `Input.From<T>(raw)`, and `JsonSerializer.Deserialize<Input<T>>(json)` always produce an `Input<T>` without wrapping it in `ParseResult`. Inspect `input.Raw`, `input.Errors`, `input.IsValid`, and `input.ToErrorMap(...)` for supplied-field errors (omitted required fields and cross-field checks remain deferred; explicit `null` on a required field reports `MissingRequired`). Call `input.Parse()` or `T.Parse(input)` (or `T.Parse(raw)`) for full domain creation returning `ParseResult<T>`.
- **Boundary wire-casing (`#1669`).** Setting `{ "boundary": { "casing": "camel" } }` in `trulic.json` makes generated boundary parsers and `JsonSerializer` converters read and write camelCase JSON keys and emit camelCase `ParseError.Path` segments. Default remains verbatim PascalCase (`"pascal"`). Normalized collisions fail analysis at both fields (`TRULIC2198`); invalid config fails with `TRULIC4022`.
- **Host JSON alignment (`#1645`).** Plain records and standalone union/error case records now ship type-level boundary converters matching `Parse`, throwing `JsonException` with the exact field path when a payload fails creation parsing.

## 0.6 — 2026-11

### 2026-11 — C# draft type (#1432)

Generated `ParseDraft` returns `ParseResult<Draft<T>>`. A host can inspect the
input through `Draft<T>.Input`, including whether a required field was supplied.
Call `Draft<T>.Validate()` to obtain the full parse result. The draft retains the
original input and uses the same parser as `Parse`, with the same values and
ordered errors for unchanged input. The required-field and null rules in 0.2
still apply, including to boxed JSON nulls.

## 0.5 — 2026-10

### 2026-10 — `UnknownEnumValue` for `enum` declarations (#353)

Adds one structural code. An `enum` value at the boundary is one scalar: a
member name, a declared alias (`PastDue as "past_due"`), or a discriminant
integer. A string or integer that matches none of them is `UnknownEnumValue`
at the field's path, with `Meta.availableValues` listing the member names and
aliases. A raw value that is neither a string nor an integer stays
`InvalidFormat`; an absent required field stays `MissingRequired`. Additive:
hosts that switch on `Code` gain one case.

## 0.4 — 2026-08

### 2026-08 — `Instant` and a zoneless `DateTime`; `MissingTimeZone` narrows (#794)

Renames the instant type and gives `DateTime` a new meaning. **Breaking for
hosts.** [ADR-0029](../adr/0029-replace-the-time-model-with-instant-and-zone.md)
records the model.

- **`Instant` is the timeline point.** It keeps every rule the 0.3 entry below
  states, and it keeps `System.DateTimeOffset` as its host type. A field that
  read `DateTime` before must read `Instant` now.
- **`DateTime` is a `Date` and a `Time` with no zone.** It maps to
  `System.DateTime` with `Kind.Unspecified`.
- **`MissingTimeZone` narrows to `Instant`.** A `DateTime` field ACCEPTS the
  host `Kind.Unspecified` value an `Instant` field refuses, because that value
  is what the type denotes. The stored value always carries
  `Kind.Unspecified`, whatever `Kind` the host supplied.
- **A `DateTime` field refuses a stated zone.** A text with `Z` or an offset,
  and a `System.DateTimeOffset`, both report `InvalidFormat`. Keeping either
  would drop an offset the host stated.
- **What a host must change** — rename the field type to `Instant` wherever the
  value is a point in time. Where the value is a zoneless label, keep
  `DateTime` and stop calling `DateTime.SpecifyKind`.

## 0.3 — 2026-08

### 2026-08 — `MissingTimeZone`; a host instant must carry its own offset (#724)

Adds one structural code to the vocabulary and narrows what an instant
coercion accepts. **Breaking for hosts.** The ADR "Host instants must carry
their own offset" records the rule and why it refuses instead of repairing.

- **`MissingTimeZone`** — a new **structural** code. The parser reports it when
  the zone is the one part a well-formed instant input does not supply. Every
  other unreadable input stays `InvalidFormat`, so the code names the part a host
  has to add.
- **Acceptance rule** — the offset comes from the value, never from the machine.
  A `System.DateTimeOffset` is accepted at any offset and normalized to UTC. A
  `System.DateTime` is accepted only with `Kind.Utc`; `Kind.Unspecified` and
  `Kind.Local` are refused. A text is accepted only when it matches a closed set
  of ISO 8601 formats that each carry a zone, and is normalized to UTC.
- **Text outside the ISO 8601 set is refused**, even where a lenient parser could
  read it. An RFC 1123 date and a fraction finer than 100 ns are the two cases a
  host is most likely to meet; both report `InvalidFormat`.
- **What changed for a host** — the parser used to supply the missing offset from
  the machine's local zone, so one input produced a different instant on a
  different machine, and `default(DateTime)` threw out of `ParseResult` where the
  offset was positive. A host reading a UTC column into a `System.DateTime`
  (EF Core, Dapper, `System.Text.Json`) now needs one call to
  `DateTime.SpecifyKind(value, DateTimeKind.Utc)` at that seam.
- **`Date` and `Time` are unchanged in what they accept**, and corrected in what
  they read: a `System.DateTime` is still accepted under every `Kind`, and a
  `System.DateTimeOffset` now yields its **UTC** date or time rather than its
  unnormalized local-to-the-offset one.
- **The refusal is a soundness floor.** No `trulic.json` key lowers it.

## 0.2 — 2026-07

### 2026-07 — Draft-mode null-vs-absent tightening; null≡absent≡None affirmed (#379)

Clarifies two boundary semantics that were unspecified; no change to the
`ParseError` / `ParseResult` shape or the error-code vocabulary.

- **null ≡ absent ≡ `None`** — for an `Option` field, a present-but-null key and
  an omitted key are indistinguishable and both bind to `None`; for a required
  field both carry `MissingRequired`. This is the v1 contract, matching how
  mainstream JSON serializers render an unset optional. This format cannot distinguish clearing a field from leaving it unchanged.
- **Draft-mode tightening** — `ParseDraft` still defers `MissingRequired` for a
  genuinely **absent** required field, but an **explicit `null`** on a required
  field (including a union variant payload field) is now reported as
  `MissingRequired` even in draft mode: it is an affirmatively-sent invalid
  value, not an unfilled one. The `MissingRequired` draft-skip in the 0.1
  entry below is narrowed accordingly (absent only, not present-null).
- **`ParseDraft` ⊄ `Validate`** — affirmed as contract: draft success does not
  imply `Validate` success; completeness and cross-field invariants are deferred
  by design, so a draft must reach the core only via a full `Parse` / `Validate`.

## 0.1 — 2026-06

### 2026-06 — Initial accumulating boundary-parser contract (#269)

Locks the contract that generated parsers (#270) and hand-written wrappers
both conform to:

- **`ParseError`** — `Path` (dot-and-indexer notation), `Code` (standard
  vocabulary or `Custom:`-prefixed user kind), optional `Message`, optional
  `Meta` (flat string→string map). `Code` is the stable handle; `Message` is
  not contract text.
- **`ParseResult`** — `Value` (populated iff `Errors` is empty), `Errors`
  (accumulated in deterministic order), `IsSuccess` (`Errors.length == 0`), and
  `ToErrorMap()` — a pure, framework-agnostic projection grouping errors by
  `Path` into the shape ASP.NET `ValidationProblemDetails` / `ModelStateDictionary`,
  RFC 7807 ProblemDetails, and GraphQL error extensions consume.
- **Path format** — dot-notation with bracket indexers, mirroring the
  language's deep-path syntax (language-reference §5.2). The path is **type-
  structural**, not a literal index into the raw input: `""` is the root,
  list elements use `[i]`, map entries `["key"]`, and a union payload carries
  the variant name as a path segment (`payment.Card.Number`) even though the
  raw input is internally-tagged and flat. JSON Pointer was rejected on
  consistency grounds.
- **Union input encoding** — internally-tagged: `{ "$type": "Variant", …fields }`.
  The `$type` value selects the variant and payload fields are its siblings.
  `$type` is collision-proof (not a legal Trulic identifier). A missing or
  unrecognized `$type` is an `UnknownUnionTag` at the union's path, with
  `Meta.availableTags` listing the declared variants.
- **Standard error codes & mapping** — `MissingRequired`, `InvalidFormat`,
  `OutOfRange`, `InvalidLength`, `EmptyList`, `UnknownUnionTag`,
  the `Invalid<TypeName>` family for typed aliases (e.g. `InvalidEmail`), and
  `Custom:<Kind>`. The mapping from a `check` rejection kind to a code is
  deterministic, total, and **hybrid**: an explicit recognized name (standard
  or `Invalid<AliasName>`) wins; otherwise, for a single-subject check only,
  an unambiguous predicate shape rescues a would-be `Custom:` to a standard
  code (range → `OutOfRange`, `.length` → `InvalidLength`, non-empty-list →
  `EmptyList`); else `Custom:<Kind>`. Documented in `docs/parse-codes.md`.
- **Draft mode** — `ParseDraft` skips `MissingRequired` for absent fields, any
  cross-field shape-level check, and any check on an absent field; it still
  enforces every check on present fields, nested-shape validation (recursively
  in draft mode), and union discriminator validation.
- **Accumulation order** — declaration order of fields, depth-first through
  nested shapes, index order through lists, lexicographic key order through
  maps; cross-field shape-level checks accumulate after all per-field checks
  for that shape.
- **Cross-field checks** — a shape-level `check` referencing more than one
  field is deferred until the fields **it references** have parsed
  successfully; a failure on an unrelated field does not suppress it. A
  failing cross-field check anchors its `Path` to the shape root.
- **PII redaction** — a `ParseError` for an `@PII`-tagged field redacts the
  offending value from `Message` and `Meta`, and the redaction **propagates
  through the subtree** (nested shapes, lists, maps, union payloads under the
  tagged field), keeping each error's path and code (governance rules, §9.3).
