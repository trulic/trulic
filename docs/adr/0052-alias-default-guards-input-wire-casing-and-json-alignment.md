# ADR-0052: Alias Default Guards, Cross-Assembly Host Analyzers, `Input<T>`, Wire Casing, and Record JSON Alignment

**Status:** Accepted  
**Date:** 2026-12-15  
**Related:** #1759, #1577, #1760, #1560, #1775, #1761, #1669, #1645

## Context

Host C# applications could bypass Trulic's domain rules in five ways at the boundary and struct level:

1. Passing `null` to a constrained alias over a reference type reached the alias's `check` predicate and threw `NullReferenceException` instead of rejecting structurally (#1577).
2. Zero-initializing a constrained alias struct (`default(T)`, `new T()`, default array element) produced an unvalidated value whose `.Value` read, comparison, arithmetic, or JSON write succeeded silently (#1760), and no compile-time diagnostic warned host authors about explicit defaults (#1560).
3. Roslyn host analyzers (`Trulic.Analyzers`) only detected generated types via syntax trees (`*.g.cs`) and only shipped with `Trulic.SourceGenerator`, going silent when an application referenced a compiled domain library (#1775).
4. `Draft<T>` required wrapping partial forms in `ParseResult<Draft<T>>` and failed to construct when any supplied field had an error, making progressive form binding awkward (#1761).
5. Plain records and standalone union/error case records lacked type-level `System.Text.Json` converters (#1645), and wire keys had no `trulic.json` camelCase setting (#1669).

## Decisions

### 1. Null-before-predicate and classified alias default guards (#1577, #1760)

- Constrained aliases whose base is a reference type reject `null` as `MissingRequired` before evaluating any `check` predicate in `Validate`, `Create`, the constructor, entry re-checks, and boundary parsers.
- At emit time, `AliasDefaultClassifier` evaluates each constrained alias's zero value via `CoreJudge` (no solver) into `Valid`, `Invalid`, or `Unknown`:
  - `Valid`: no extra struct field and no runtime guard on reads.
  - `Invalid` / `Unknown`: for reference-backed aliases, `__value is not null` guards reads with zero extra bytes; for value-backed aliases, a `private readonly bool __initialized` flag guards reads (`Value`, `Deconstruct`, operators, `Equals`, `GetHashCode`, `CompareTo`, conversions, and JSON `Write`). `ToString()` and `[DebuggerDisplay]` remain safe and never disclose redacted values.

### 2. Metadata-based, transitively packaged host analyzers (#1560, #1775)

- Every generated declaration carries `[TrulicGeneratedAttribute]`; constrained aliases also carry `[TrulicAliasDefaultAttribute(kind)]`.
- `Trulic.Analyzers` resolves `Trulic.Runtime` from referenced assemblies (never matching fake host types) and inspects metadata attributes, giving identical diagnostics in same-assembly and cross-assembly hosts.
- `AliasDefaultAnalyzer` reports `TRULICA003` (Error) for explicit defaults of `Invalid` aliases and `TRULICA004` (Warning) for `Unknown` aliases, staying silent on `Valid` aliases, `default(T?)`, and initializer assignments.
- `Trulic.Runtime` bundles `Trulic.Analyzers.dll` under `analyzers/dotnet/cs/` so downstream applications referencing a domain library receive all host analyzers without referencing `Trulic.SourceGenerator`.

### 3. `Input<T>` replaces `Draft<T>` (#1761)

- `Draft<T>`, `ParseDraft`, and `Draft<T>.Validate()` are removed and replaced by `Input<T>` (`Raw`, `Errors`, `IsValid`, `ToErrorMap`, `Parse()`).
- Generated types expose `T.ParseInput(object?)` (chosen over `T.Input` to avoid `TRULIC2169` collisions with domain types named `Input`), `T.Parse(object?)`, and `T.Parse(Input<T>?)`, alongside `Input.From<T>(object?)` and `JsonSerializer.Deserialize<Input<T>>(json)`.
- `Input<T>` always constructs and reports supplied-field errors only (explicit `null` on a required field still reports `MissingRequired`), while `input.Parse()`, `T.Parse(input)`, and `T.Parse(raw)` execute the same full creation parser.

### 4. Boundary wire casing and type-level JSON converters (#1669, #1645)

- `trulic.json` accepts `{ "boundary": { "casing": "camel" | "pascal" } }` (default `"pascal"`, inherited across workspaces). Collisions under normalized casing fail analysis at both fields (`TRULIC2198`); invalid config fails with `TRULIC4022`.
- Every shape, entity, union, and standalone union/error case record emits a type-level `JsonConverter` calling the boundary parser and throwing exact `System.Text.Json.JsonException` with `JsonException.Path` populated (attaching `IReadOnlyList<ParseError>` via `ConditionalWeakTable` for nested path rebasing).
- Fast path (`options.PropertyNamingPolicy is null && options.Converters.Count == 0`) invokes `ParseAt` / `__Write0` directly with zero extra allocation; slow path preserves host `PropertyNamingPolicy` (under default `"pascal"`) and host `JsonConverter<TUnion>` registrations while keeping exact field error paths.

## Alternatives Rejected

- **Adding `[JsonRequired]` / per-property converters instead of type-level record converters:** Does not reject `null` required fields, cannot run cross-field checks, cannot support `private` constructors or creation/restoration governance (#1764–#1766), and multiplies generated converter classes per field.
- **Naming the static factory `T.Input(raw)`:** Collides with any Trulic declaration named `Input` (`TRULIC2169` / CS0542). `T.ParseInput(raw)` avoids the collision while keeping `Input<T>` and `Input.From<T>(raw)`.
- **Throwing a `JsonException` subclass for parse error propagation:** Breaks host `catch` / `Assert.Throws<JsonException>` exact-type checks. Storing structured errors in a `ConditionalWeakTable<JsonException, IReadOnlyList<ParseError>>` keeps exact `JsonException` identity and `Path`.
