---
status: accepted
date: 2026-09-03
---

# `String` orders by code point, not by UTF-16 code unit

Two surfaces stated the order of two `String` values and they disagreed.
§3.1.2 of `docs/language-reference.md` promised "raw code points", and the
§3.12 intrinsic table promised it twice more, for `.sort` and for `keys`. The
runtime compared UTF-16 code units: `string.CompareOrdinal` for an alias's
`CompareTo`, `StringComparer.Ordinal` for a `.sort` key and a map's key order.

The two answers differ on one class of value. A supplementary character is
stored as a surrogate pair, and a lead surrogate is `D800`–`DBFF`, which is
below `E000`–`FFFF`. So `"😀"` (U+1F600) compared below `"￿"` (U+FFFF) at run
time, and above it under the documented rule.

#944 removed the disagreement between the four call sites by routing every
emitted ordering through `TrulicOrdering` in the runtime. This decision says
which unit that one function keeps.

## Decision

**`TrulicOrdering.CompareText` orders two `String` values by Unicode code
point.** The result is the lexicographic order of the two code-point
sequences, which is the unit `.length` already counts.

Ill-formed UTF-16 has no code point. A lone surrogate orders by its own code
unit, which places it inside `D800`–`DFFF`: below the BMP tail and below every
supplementary character. That keeps the order total over every `string` the
host can hold. The boundary parsers reject ill-formed input rather than order
it, so the rule reaches only a value a host-side constructor builds.

## Why

**A UTF-16 code unit is not a value this language can name.** §3.12 gives
`String` exactly `length`, `contains`, `split`, `toLower`, `toUpper` and
`text`. There is no `charAt`, no index and no slice. `.length` counts code
points, `split` cuts on whole strings, and `Encoding.ToUtf8` yields bytes. The
code unit is unobservable everywhere in the language **except in the answer of
`<`**. Any total order is legitimate where it is unobservable — that is what
lets a map choose its internal store freely — but `keys` surfaces this one, so
that defence is not available.

**A stakeholder reads the generated documentation.** "Sorts by code point" is
explicable. "😀 sorts below ￿ because surrogates were retrofitted under the
BMP tail" is not.

**The prover already reads the other unit.** `String` is an uninterpreted sort
today (ADR-0028), so nothing depends on the order yet. The obvious widening is
Z3's string sort, whose `str.len` counts code points and whose `str.<=` is
code-point lexicographic — measured on Z3 5.1.0, the version #890 brought in.
Choosing the runtime's unit now costs nothing; choosing it after that widening
would mean a proof discharged against one unit and a runtime answering in the
other, which is the #831 shape.

## What this decision does not claim

**Not portability.** An argument that code-point order is forced because UTF-8
byte order equals it was raised and **withdrawn**. There is no second backend,
no emitter interface and no second code generator; `TypeMappingPolicy.trulic`
hardcodes `"String" => "string"`. That argument was roadmap fiction.

**Not that the other answer is illegitimate.** `string.CompareOrdinal` is
precisely specified, deterministic and machine-independent, and it satisfies
everything §3.1.2 asks of a comparison apart from the unit. Calling code-unit
order "an artifact" and concluding it is therefore not a real alternative
dresses a preference as a necessity. This is a preference for the language's
own model of text over the host's storage of it, and it is stated as one.

**Not alphabetical order.** Neither unit puts Swedish `å` after `z`.
`sort(p => p.Name)` is not name order under either answer (#909), and this
decision does not improve that.

**Not `Bytes`.** A `Bytes` has no order and stays refused (TRULIC2055,
ADR-0020). The seam answers `String` ordering only.

## Cost

**The runtime moves.** `.sort` order and `Map.keys` order change for an
adopter holding text above the Basic Multilingual Plane, and `keys` order is
documented output. Nothing in this repository moves: there is no non-BMP text
in `examples/`, `stdlib/` or `patterns/`, and every ordering test was written
over BMP data. An adopter's data is not this corpus, which is why the cost is
written here rather than left to be discovered.

**A comparison of BMP-only text is unchanged**, and that is the whole
population an ASCII or Latin-1 domain holds.

**Speed.** netstandard2.0 carries no `Rune` and no `CommonPrefixLength`, so
the comparison is a hand-written scan. It walks code UNITS, which is one
comparison per character, and decodes a code point only where the two strings
differ. Measured against `string.CompareOrdinal` (`TextOrderingBenchmarks`):
1.9× at 8 characters, 2.0× at 64 and 7.9× at 512, for a pair that shares
everything but its last character — the worst case, because the host's scan
vectorizes and this one cannot. A pair that differs early costs a few
nanoseconds either way. Decoding at every step instead of only at the
difference measured 17× at 512 characters, which is why the scan is over units.

## Consequences

- §3.1.2 states the unit, the supplementary-character consequence, the
  lone-surrogate rule and the proof tier's position.
- The §3.12 rows for `.sort` and `keys` say "by code point" rather than
  "ordinal", because "ordinal" is the word that let the two readings coexist.
- `TrulicOrdering.CompareText` is the only place the unit lives.
- The order stays consistent with equality, which `TrulicMap` key identity
  depends on: the scan returns zero only after reading equal units to the end
  of both strings, so code-point equality and code-unit equality are one
  answer.
