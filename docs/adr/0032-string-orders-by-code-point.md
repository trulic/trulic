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

Ill-formed UTF-16 is not a sequence of Unicode scalar values, but every unit
in it still names a code point: an unpaired surrogate is a SURROGATE code
point, in `D800`–`DFFF`. So it orders by that code point like anything else —
below the BMP tail and below every supplementary character — and the rule needs
no exception for it. That keeps the order total over every `string` the
host can hold, which is what `Map` key identity needs — a comparison that
throws or that calls two distinct values equal would lose a key. §3.1.2 states
the rule in one sentence and defers the mechanics here.

The boundary parsers reject ill-formed input rather than order it, but two
routes reach a rule anyway: a source literal, since `\uXXXX` takes four hex
digits with no pairing check and lex-time NFC leaves a lone surrogate
unchanged, and a host-side constructor.

### Why the scan backs up one unit

`CompareText` walks UTF-16 units and decodes only where the two strings
differ. That index need not be where a code point starts: when the shared unit
before it is a high surrogate, that unit opens the code point the difference
falls inside, and reading from the difference compares halves of different
characters. `"\uD83D\uDE00"` against `"\uD83D\uFFFF"` is the case — the trail
units say `DE00` (56,832) is below `FFFF` (65,535), while the code points say
`1F600` (128,512) is above `D83D` (55,357).

Backing up one unit fixes it, and `index - 1` is a decode boundary on BOTH
sides: a high surrogate is never the second half of a pair, and the prefix is
shared, so the same unit sits there on each. Four continuations follow from
that position, and two reads cover all of them:

- **Both sides close the pair.** Two supplementary code points, ordered by
  their trails, which is monotone in the code point.
- **One closes, the other does not.** A value at or above `0x10000` against a
  lone lead in `D800`–`DBFF`, so the pair wins.
- **Neither closes.** Both decode to the SAME lone lead. This is the only case
  that reads equal, which is why a second read follows rather than a plain
  return: it advances one unit and compares what comes after.

The equal-reading case is reachable ONLY after the back-up, because
`char.ConvertToUtf32` is injective in its lead — two distinct starting units
cannot decode to one scalar. `TextCodePointOrderTests` crosses every unit
sequence of length at most three over the alphabet that separates these cases,
so a scan that skips the back-up fails rather than drifts.

## Why

**A UTF-16 code unit is not a value this language can name.** §3.12 gives
`String` whole-string operations, code-point `length` and `slice`, and ordinal
`startsWith` and `endsWith`. There is no `charAt` or index. `slice` selects
whole code points, `split` cuts on whole strings, and `Encoding.ToUtf8` yields
bytes. The code unit is unobservable everywhere in the language **except in
the answer of `<`**. Any total order is legitimate where it is unobservable —
that is what lets a map choose its internal store freely — but `keys` surfaces
this one, so that defence is not available.

Ill-formed text looks like an exception and is not one. An unpaired surrogate
is not a scalar value, so it is tempting to say the order falls back to the
code unit there — but `D800`–`DFFF` are code points, and what the comparison
reads is the surrogate code point, which merely happens to equal the unit
numerically. The unit stays unobservable, and the order stays one rule rather
than a rule with a carve-out. A reader who meets `"\uD800"` in a `check` is
owed that answer, which is why the Decision states it.

**The rule has to be explicable, and a stakeholder reads it.** "Sorts by code
point" can be stated to a domain expert. "😀 sorts below ￿ because surrogates
were retrofitted under the BMP tail" cannot. The rendered surface carries it:
`docs/generated/examples/Examples.GroupAndRank.md` and its `docs.json` say
`keys` is "ascending by code point", because the rule that decides a tie
between two media belongs in the rule's own documentation.

**The prover will read code points, and it is the second implementation.**
`String` is an uninterpreted sort today (ADR-0028), so no proof depends on the
order yet. The obvious widening is Z3's string sort, whose `str.len` counts
code points and whose `str.<=` is code-point lexicographic — measured on
Z3 5.1.0, the version #890 brought in.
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
decision does not improve that. Linguistic order can affect a business
decision, but it needs explicit, versioned collation data. #932 records the
planned contextual `sort(key, Collation)` operation with a host-supplied
comparer; the current language does not ship it.

**Not `Bytes`.** A `Bytes` has no order and stays refused (TRULIC2117,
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
nanoseconds either way.

Two qualifications on those figures. The baseline calls `string.CompareOrdinal`
directly while the subject goes through the seam's generic dispatch, which #944
had already imposed; the early-difference rows measure that dispatch alone at
3–5 ns, flat in length, so at 8 characters most of the 3.3 ns delta is the seam
rather than the unit. And the number is per COMPARISON: `.sort` over n items
and a `Map` build both spend O(n log n) of them, so the multiplier compounds.
The 512-character worst case is the figure an adopter should plan against.

The two surrogate paths cost a few nanoseconds each
(`AstralTextOrderingBenchmarks`): 3.6 ns to decode a code point from each side
where the strings differ at their first unit, and 4.7 ns where they share a
lead surrogate and the scan must walk back to the start of the code point the
difference falls inside. Neither has a useful baseline — the host answers both
pairs in under two nanoseconds, at or near the measurement floor.

Decoding at every step instead of only at the difference measured 17× at 512
characters, which is why the scan is over units.

## Consequences

- §3.1.2 states the unit, the supplementary-character consequence, the
  lone-surrogate rule in one sentence and the proof tier's position. The
  surrogate mechanics and the totality argument live here, so the section a
  domain modeller reads does not carry the host's storage model.
- The §3.12 rows for `.sort` and `keys` say "by code point" rather than
  "ordinal", because "ordinal" is the word that let the two readings coexist.
- `TrulicOrdering.CompareText` is the only place the unit lives. Every other
  surface that states how text orders cites this decision instead of naming a
  unit of its own — the language reference, the binder's scalar table and the
  diagnostic that reports it, the `.sort` lowering, the map projections, the
  affected ADRs, the CHANGELOG, the tests that state the rule as prose, and a
  rendered example page.

  That is a CLASS, not a roster, and deliberately so: a list of the surfaces
  that restate a rule goes stale the way the rule itself did, and it cannot be
  checked without redoing the search that would have found the members anyway.
- **Changing the unit again means a sweep by CLAIM, and here is what one
  costs.** Grep `ordinal`, `code unit`, `UTF-16` and `CompareOrdinal` across
  `docs/`, `src/`, `CONTEXT.md`, `AGENTS.md`, `CHANGELOG.md`, `README.md` and
  `vscode-extension/` — AGENTS.md names the ADRs, `CONTEXT.md` and the language
  reference as the three a correction must reach — then put every hit in one of
  five buckets. Only the last moves; the fourth is where the judgment is, and
  it is why this cannot be done by pattern:

  1. A C# identifier — `StringComparison.Ordinal` and its kin. Thousands of
     them, and none is prose.
  2. An EQUALITY or matching claim — declared equality, map key identity,
     duplicate literal patterns, `contains`, `split`. Unaffected, because the
     two units agree on equality.
  3. A COMPILER-INTERNAL ordering — module names, file paths, reflection
     output, a hasher's fold order. Not a Trulic `String`.
  4. A machine-versus-linguistic CONTRAST, where "ordinal" names the opposite
     of a locale rather than the unit under test, and every discriminator is
     ASCII so both units answer alike. These are correct as written and must
     be left alone. This is where the judgment goes, and a sweeper who has no
     bucket for them will change text that is not wrong.
  5. An ORDER claim about a Trulic `String`. Only these move.

  No gate finds bucket 5. #829 asked for a verbatim-duplication detector and
  was declined. A paraphrase — "carries concatenation and ordinal ordering",
  "all comparison and search operations are ordinal", "the UTF-16 code unit,
  as before" — is invisible to every pattern that can be written (#813). That
  is the whole reason this recipe is recorded rather than left to a gate.
- The order stays consistent with equality, which `TrulicMap` key identity
  depends on: the scan returns zero only after reading equal units to the end
  of both strings, so code-point equality and code-unit equality are one
  answer.
