# Architecture & Tooling

> [Back to README](../README.md)

The Trulic tooling **is** a **.NET Source Generator** (v0.1 implementation in `src/`).

## 1. Tooling Stack

1. **Frontend (Parsing)**: A hand-written recursive-descent parser with error recovery parses `.trulic` files into a custom AST, reporting every independent syntax error with construct-aware messages and fix-it suggestions.
2. **Middleend (Analysis & Verification)**:
   - **Structural Verification**: Validates type safety, contract completeness, and semantic correctness via AST analysis.
   - **TCC Computation**: Calculates Trulic Cyclomatic Complexity from the AST to determine required verification obligations.
   - **Contract Validation**: Ensures all declared rejection kinds are demonstrated and no undeclared rejections occur.
3. **Backend (Code Generation)**: Uses string-based C# generation to emit two artifacts:

- **Domain Code**: Safe, idiomatic host-language implementation of the Trulic logic.
- **Test Suite**: Host test files translated from Trulic verification blocks. Each verification becomes a test case that exercises the domain code and validates contract obligations.

**Key Architectural Approach**: The tooling translates verification blocks into standard host tests. This delegates execution to the host runtime, ensuring fidelity between testing and production while maintaining Logic Completeness guarantees via contract-based verification obligations.

## 2. Interoperability

Trulic creates a "Functional Core" within an "Imperative Shell".

## 3. Exposure Pattern (Facade)

The Source Generator emits two parallel surfaces:

1. **Static Core**: A `public static partial class` containing the typed Trulic functions. Parameters use the validated Trulic types (`Email`, `Money`, custom shapes).
2. **Static Facade**: For functions whose parameters use type aliases, a `public static class <ClassName>Facade` is emitted alongside the core. Facade methods accept the alias base types (e.g. `string` where the core takes `Email`), validate the input via the alias's `check` constraints, and delegate to the core. Invalid inputs are rejected through the standard `Result<T, ValidationError>` channel.

The facade exists to spare host code from constructing validated Trulic types when the input arrives as a primitive. Host code that already holds a validated Trulic value calls the core directly.

## 4. Serialization & Persistence

Trulic treats serialization as a high-risk boundary. Tooling could generate artifacts to ensure data integrity at rest.

- **JsonConverters**: Custom `System.Text.Json` converters could be generated for all Aliases and Shapes. They enforce validation during deserialization, throwing standard `JsonException` if invariants are violated.
- **Persistence Hooks**: For document stores (e.g., RavenDB), tooling could generate validation extensions for `OnLoad` lifecycle events. Loaded objects are validated immediately to prevent invalid data from persisting unchecked within application memory.

## 5. Runtime ABI

`Trulic.Runtime` ships the hand-written types that generated code and host code both depend on — `Option<T>`, `Result<T, E>`, `TrulicList<T>`, `TrulicMap<TKey, TValue>`, `ValidationError`, `DomainOutcome<T>`, the `IDomainIntent` / `IDomainEvent` markers, and `TrulicTagAttribute`. Because every consumer's C# binds against these, an accidental change to their public surface is a breaking change for the whole ecosystem.

The public surface is pinned with [`Microsoft.CodeAnalysis.PublicApiAnalyzers`](https://github.com/dotnet/roslyn-analyzers/blob/main/src/PublicApiAnalyzers/PublicApiAnalyzers.Help.md). Two checked-in files declare the API:

- **`PublicAPI.Shipped.txt`** — the surface released in a shipped version.
- **`PublicAPI.Unshipped.txt`** — surface added since the last release.

Any public member missing from both files fails the build; any listed member that no longer exists fails the build. The result is that every change to the runtime surface shows up as a reviewable diff on these files, separate from the code diff.

**Workflow:**

- *Adding API* — build once; the analyzer reports the new member. Add the suggested line to `PublicAPI.Unshipped.txt` (the IDE "Add to public API" fix, or `dotnet format analyzers src/Trulic.Runtime/Trulic.Runtime.csproj --diagnostics RS0016` from the CLI, does this automatically).
- *Shipping a release* — move every line from `PublicAPI.Unshipped.txt` into `PublicAPI.Shipped.txt`.
- *A deliberate breaking change* — edit `PublicAPI.Shipped.txt` directly. The diff is the record that an ABI break happened, and reviewers should treat it as such.

Behavioral invariants that a signature baseline cannot express — for example, that the value types stay structs whose `default` is the empty / `None` case — are guarded by `RuntimeAbiTests` in `Trulic.Compiler.Tests`.

## 6. Source Compatibility

Pre-1.0, Trulic offers **no cross-version compatibility guarantees** for `.trulic` source. A package authored against one version cannot be assumed to parse, semantically resolve, or hash identically under another. Producers and consumers of shared `.trulic` source must pin the same Trulic toolchain version.

Each package may declare the Trulic language version it targets in its manifest:

```json
{
  "trulic_lang": "0.1"
}
```

Semantics pre-1.0:

- Informational only — the compiler reads the field but does not gate compilation on it.
- Recommended for in-repo modules; required for any package published for cross-team consumption (post-package-manager).
- Cross-team source sharing **requires global toolchain alignment**; the field is a record of what the source was tested against, not a forward-compatibility promise.

Post-1.0 the field becomes the anchor for compatibility ranges (`trulic_lang_min` / `trulic_lang_max`) and the version-aware Logic Hash. That mechanism is out of scope here.

The intent for post-1.0 is that most language changes will be backwards-compatible. Pre-1.0, that intent does not bind. The honest position is: pin the toolchain across producers and consumers; expect breakage on language updates.

