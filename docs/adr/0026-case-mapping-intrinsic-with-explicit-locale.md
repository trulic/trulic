---
status: accepted
date: 2026-08-14
amended: 2026-12-10
---

# Case mapping is an intrinsic with an explicit locale, not a stdlib extern

> **Amendment 2026-11-05 (#792).** "Comparison never folds" stays true of the
> comparison operators. A rule set measured in #792 compares keys case
> insensitively at nine decision sites, and every one is ordinal, with no
> locale. The spelling with this ADR's members, `a.toLower(L) == b.toLower(L)`,
> is a different predicate: the final sigma `ς` and the sigma `σ` stay two
> code points when mapped down, so lowercase equality says that they differ,
> and both map up to `Σ`. `String` therefore gets one named member,
> `a.equalsIgnoringCase(b)`, with no `Locale`. Its definition is
> `a.toUpper(Locale.Invariant) == b.toUpper(Locale.Invariant)`, and the
> runtime computes it through that mapping, so `ς` equals `σ`. It is a case
> mapping, not a fold, for the reason below: `ß` does not
> equal `SS`. §3.1.2 states both limits, and the host case tables that all
> three members read.

> **Amendment 2026-09-03.** The original said comparison is "ordinal", twice,
> and attributed the word to §3.1.2. ADR-0032 moves the unit to the Unicode
> code point and §3.1.2 no longer uses "ordinal" for an order, so the word is
> replaced below. The decision is untouched: this ADR's argument is that
> comparison is machine-independent and never folds case, which both units
> satisfy — the locale belongs on `.toLower` / `.toUpper` either way.

A group-and-rank rule must fold its grouping key inside the rule (#729). The
host cannot pre-fold, because the fold *is* the key. Trulic had no case
operation at all, and §3.1.2 fixes the current comparison operators as a
machine-independent order over the text itself (by code point since
ADR-0032). Those operators do not perform linguistic collation.

## Decision

`String` gets two intrinsics, `.toLower(locale)` and `.toUpper(locale)`. Each
takes a `Locale`, a built-in union with the variants `Invariant`, `Turkic` and
`Lithuanian`. The comparison operators never fold; the one case-insensitive
comparison is the named member of the 2026-11-05 amendment. Linguistic comparison stays outside these
operators. [ADR-0034](0034-collation-is-a-capability.md) adds contextual
`sort(key, Collation)`: the rule selects explicit collation data, and the host
supplies its comparer.

## Why an intrinsic and not a stdlib extern

ADR-0015 says the stdlib holds what an adopter cannot author, and locale
tailored casing qualifies. The mechanics refuse it anyway.

Every extern returns a `Result`. `ExternContracts.ReturnsResult` is
`func.Rejects is not null || func.Kind == FunctionKind.Extern`, unconditional,
and `FunctionEmitter` wraps each body in `Result.Ok<T, ExternFault>` with a
catch arm. So `Standard.Text.ToLower(m.Media, Locale.Invariant)` would have
type `Result<String, ExternFault>`, and `xs.map(…)` over it would give a list
of results, not a list of keys.

To unwrap, a media-ranking rule must declare `rejects ExternFault`. That is a
rejection kind with no domain meaning, in a language whose closed rejection
set exists to keep contracts honest. An extern is a declared function and requires a call by name ([ADR-0082](0082-call-declared-functions-by-name.md)).

ADR-0015 governs where library code lives. This is not library code. It is a
member call in an expression, beside `.split` and `.contains`.

## Why a case mapping and not a case fold

A case fold is the correct primitive for key equality. Trulic does not offer
one, for two reasons.

The platform exposes no case-folding API on netstandard2.0. Only a shipped
fold table would give one.

A fold table would also be a second source of Unicode data. `TrulicString.Nfc`
already calls `string.Normalize`, so NFC reads the host's Unicode tables. A
committed fold table beside it would make one string operation stricter than
its neighbour, and the weaker of the two still sets the guarantee.

So the operation is a case mapping, and the name says so. It does not merge
`ß` with `ss`. It does not decompose `ﬀ`. §3.1.2 must state both limits when
the members land.

## Why the locale is explicit

The purity gate bans ambient locale only — `CultureInfo.CurrentCulture` and the
current-culture comparers (`BannedSymbols.txt`). A named culture is permitted.
This is the `Moment` rule: the clock is banned, a passed timestamp is not.

A closed union is the honest model, because the set is closed by Unicode.
`CaseFolding.txt` and `SpecialCasing.txt` tailor for Turkic and Lithuanian and
nothing else. An open locale tag would take behaviour from host data for tags
nobody chose, and its verify vectors would be unbounded.

## Consequences

- `Locale` is the first built-in union an author **constructs in Trulic
  source**. `ExternFault` is a built-in union already, and it resolves as a
  general type name — `SymbolTable.IsBuiltInTypeName` admits it without
  `includeErrorTypes`, because it sits in the built-in TYPE set as well as the
  error set. `ForeignVariantPatternAnalyzer` records the same fact. So type
  resolution and `match` over a built-in union subject are exercised today.
  Variant construction is not: an `ExternFault` value only ever comes from the
  emitted extern wrapper, never from a line an author wrote. That gap is what
  needs a test grid.
- Proofs over the case mappings refuse. See ADR-0028.
