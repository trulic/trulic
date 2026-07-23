# Issue #475 — Runtime API consistency/DX plan

> Status: proposal, 2026-07-23. Plan for the remaining work in
> [#475](https://github.com/trulic/trulic/issues/475); reflects `main` as of that date.

## Scope and current state

#475 names five API-consistency traps in `Trulic.Runtime` / stdlib. Two are already
partially or fully resolved on `main`; the plan below covers what remains.

| # | Item | State on `main` |
|---|------|-----------------|
| 1 | Null-value policy inconsistent across `Option` / `Result` / `TrulicList` / `TrulicMap` | **Partial.** `Option` (#511) and `TrulicMap` (`Set`, `Of`, #517) already reject null. `Result.Ok/Error` and all `TrulicList` write paths still accept null. |
| 2 | `ValidationError(Path, Message, Code)` vs `ParseError(Path, Code, Message)` transposed | Open |
| 3 | `TrulicList.Get` split out-of-bounds exceptions | **Done** (landed with #517: `CheckIndex` in `TrulicList.cs:32`, pinned by `Indexer_IndexBeyondIntRange_ThrowsArgumentOutOfRange` — the throwing path moved from `Get` to the `this[long]` indexer in #393). No work left. |
| 4 | `TrulicMap.Of` silent last-wins on duplicate keys | Open (`TrulicMap.cs:113` — `builder[key] = value`) |
| 5 | `Crc32` returns signed `Int32` | Open (`stdlib/Security.trulic:148`) |

All items are runtime/stdlib-surface changes with no parser or analyzer work. Per repo
policy, ship as **one PR** rather than per-item follow-ups.

## Item 1 — complete the no-null policy

The policy is already chosen by precedent (#511): **wrapped values are never null;
reject at the write boundary with an exception naming the parameter.** Extend it to the
two remaining types.

`Result` (`src/Trulic.Runtime/Result.cs`):

- `Result.Ok(null)` → `ArgumentNullException(nameof(value))`. This kills the
  `Ok(null).ToString() == "Ok()"` ambiguity from the issue.
- `Result.Error(null)` → `ArgumentNullException(nameof(error))` — an Error carrying
  null has nothing to diagnose, the same vacuous-failure rationale as
  `ValidationResult.Error` with zero errors.
- `Map` / `MapError` selectors returning null → `InvalidOperationException` naming the
  selector, mirroring `Option.Map`'s contract (`Option.cs:39-48`) — without this, a
  null selector result would surface as a confusing `ArgumentNullException("value")`
  from the factory.
- Guard placement: in `CreateOk`/`CreateError` (the single funnel), like
  `Option.CreateSome`. `default(Result<T, E>)` still exists as a struct and still
  hashes without throwing (`ResultTests.cs:193` stays green) — the policy governs the
  factories, not the default value.

`TrulicList` (`src/Trulic.Runtime/TrulicList.cs`):

- `Add(null)`, `SetItem(index, null)`, `Repeat(null, count)` →
  `ArgumentNullException` naming the parameter. `Repeat` rejects a null item even for
  `count <= 0` — one contract, not a count-dependent one.
- `Of(...)` with a null element → `ArgumentException` naming the offending index and
  `nameof(items)`, matching `TrulicMap.CreateFrom`'s per-index message
  (`TrulicMap.cs:109-112`). A null `items` array itself → `ArgumentNullException`.
- `UpdateItem` whose delegate returns null → `InvalidOperationException` naming the
  delegate (the `Option.Map` pattern), checked before delegating to `SetItem`.

Blast radius, verified during research:

- Generated code never passes null into these factories: Trulic has no null, draft
  parsing maps null≡absent to `Option.None`, and the extern facade
  (`FunctionEmitter.cs:177-181`) wraps impl calls in try/catch → a throwing guard on a
  null-returning extern impl becomes `ExternFault.Unexpected`, which is the correct
  outcome.
- `TrulicListTests.cs:224-231` currently constructs `TrulicList.Of<string?>("a", null, "b")`
  to exercise equality with null elements; that scenario ceases to exist and the test
  is rewritten against the new guard.

## Item 2 — align `ValidationError` with `ParseError`

Change the record (`src/Trulic.Runtime/ValidationError.cs:6`) to the `ParseError`
shape and contract:

```csharp
public record ValidationError(string Path, string Code, string? Message = null);
```

- Field order `(Path, Code, Message)` matches `ParseError.cs:50-54` positionally.
- `Message` becomes optional and nullable (matching `ParseError`), which also removes
  the last adjacent same-type string pair — `Code` required, `Message` defaulted, so
  the transposition can no longer compile silently in the common case.
- Null-guard `Path` and `Code` at construction (they back equality), as `ParseError`
  does; today the record accepts nulls it later NREs on.
- Align `ToString()` with `ParseError`'s rendering (`Code at "Path": Message`) so the
  two error kinds read identically in logs.

This is a **source-breaking change** to a shipped runtime type. The repo is 0.x
(breaking changes permitted); update `PublicAPI.Shipped.txt` / `PublicAPI.Unshipped.txt`
following the pattern used by #517, and record it under `### Changed` /
**BREAKING** in `CHANGELOG.md`. Callers are confined to `ValidationResult` helpers and
tests — codegen does not construct `ValidationError` (verified by grep; only
`Trulic.Runtime` and test projects reference it).

## Item 4 — reject duplicate keys in `TrulicMap.Of`

In `TrulicMap<TKey, TValue>.CreateFrom` (`TrulicMap.cs:99-116`), replace the silent
`builder[key] = value` with a containment check; on a duplicate, throw
`ArgumentException(nameof(entries))` naming the key and the colliding index, in the
style of the existing null-entry message:

```
Entry at index 3 has duplicate key "US"; TrulicMap.Of requires distinct keys — use Set to overwrite.
```

- `Set` stays last-wins by design (it is the explicit overwrite operation); pin that
  with a regression test so the dedup change cannot leak into it.
- The generated boundary parser is unaffected and stays as-is: `ParserEmitter.cs:416`
  builds maps via `Empty` + `Set`, i.e. last-wins for duplicate JSON keys, which is
  the conventional RFC 8259 behavior and part of the parse contract, not of `Of`.
  No DSL surface change: Trulic has no map-literal syntax, so `Of` is host-facing
  C# API only.

## Item 5 — `Crc32` returns `Integer`

- `stdlib/Security.trulic:148` → `public extern Crc32(data: Bytes): Integer`, verify
  vector becomes the canonical unsigned value:
  `(Bytes.FromString("123456789")) == 3421780262` (0xCBF43926), and the doc comment
  keeps the hex reference.
- `stdlib/Security.impl.cs:53-58` → `private static partial long Crc32__Impl(byte[] data)`
  returning `crc ^ 0xFFFFFFFFu` widened to `long` (drop the `unchecked` signed
  reinterpretation). The generated partial declaration follows automatically from
  `TypeMappingPolicy` (`Integer` → `long`).
- `stdlib/Security.public.txt:11` updated to the new signature (ABI pin).
- Regenerate `docs/generated/stdlib/` (`compile docs --input stdlib ... --deterministic
  --include-mermaid`, per `docs-drift.yml`) so `Standard.Security.md` / `docs.json`
  match; check `docs/language-reference.md:3638`'s Crc32 mention for a stale
  signature.

**Secondary vocabulary note (decide in-PR, recommended: yes).** The issue flags that
Security uses `Int32` where Encoding uses `Integer` for the same numeric vocabulary.
Beyond `Crc32`, that covers `SecurityError.WeakSalt/WeakIterations` fields and the
`iterations: Int32` parameters (`Security.trulic:26-27,77,105,134`). Aligning them to
`Integer` is a small, mechanical widening (`int` → `long` in `Security.impl.cs` and
`Security.public.txt`) and finishes the vocabulary cleanup in one PR rather than
leaving a residue; it is breaking only at the 0.x stdlib ABI pin, same as the `Crc32`
change itself.

## Tests

Per the testing guidelines (happy + error path, param names and offending values in
messages, full-mapping assertions):

- `ResultTests`: `Ok(null)` / `Error(null)` throw with the right `ParamName`;
  `Map`/`MapError` null-selector-result throw `InvalidOperationException`; existing
  `default(Result)` hashing test stays.
- `TrulicListTests`: each write path rejects null (param name asserted; `Of` message
  names the index); rewrite the null-element equality tests; `UpdateItem` null-result
  contract.
- `TrulicMapTests`: `Of` duplicate-key throws with key + index in the message;
  distinct-key `Of` unchanged; `Set` overwrite regression test.
- `ValidationErrorTests`: new field order round-trips, `Message` defaults to null,
  `Path`/`Code` null guards, `ToString` rendering pinned.
- `RuntimeAbiTests` updated for any shape changes it pins.
- Stdlib verify vectors run through the existing E2E/verification corpus; the new
  `Crc32` vector is exercised there. `EmittedCodeExecutionTests` guards that the
  extern facade still round-trips.

## Gates checklist (all must pass in the PR)

1. `PublicAPI.Shipped/Unshipped.txt` — `ValidationError` reshape (and nothing else;
   null guards don't change signatures).
2. `stdlib/Security.public.txt` — `Crc32` (and, if the secondary note is taken,
   `Int32` → `Integer` across the module).
3. `docs/generated/stdlib/` regenerated — docs-drift gate.
4. `CHANGELOG.md` — `### Changed` entries with **BREAKING** markers for the
   `ValidationError` reshape, the null-policy tightening on `Result`/`TrulicList`,
   `TrulicMap.Of` duplicate rejection, and the `Crc32` return type.
5. Full test matrix: unit, E2E (Roslyn-compile of emitted code), verification tests.

## Suggested sequencing

Single PR, commits in dependency-free order: (1) `Result` + `TrulicList` null policy,
(2) `ValidationError` reshape + PublicAPI, (3) `TrulicMap.Of` dedup, (4) `Crc32` /
Security vocabulary + `public.txt` + docs regen, (5) CHANGELOG. Each commit carries its
tests.
