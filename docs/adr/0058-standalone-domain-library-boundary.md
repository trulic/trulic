---
status: accepted
date: 2026-12-15
---

# ADR-0058: Standalone Domain Library Boundary

Related: #1774, #1776, #1759. Extends [ADR-0050](0050-projects-references-and-workspaces.md). Links [ADR-0053](0053-domain-governance-explicit-restoration-and-living-docs.md) and [ADR-0054](0054-net11-csharp15-closed-hierarchies.md).

## Context

Under [ADR-0050](0050-projects-references-and-workspaces.md), one `trulic.json` compiles to one host unit — in .NET, one assembly built by the `.csproj` in its folder. When an API and a worker share a governed domain model ([ADR-0053](0053-domain-governance-explicit-restoration-and-living-docs.md)) with closed hierarchies ([ADR-0054](0054-net11-csharp15-closed-hierarchies.md)), placing the `.trulic` modules in a separate `.csproj` lets both hosts reference one assembly and the same public API.

An ordinary .NET project, however, compiles any `.cs` file in its folder, any file added through explicit or linked `<Compile>` items, any file emitted by another Roslyn source generator, and any `<InternalsVisibleTo>` attribute that exposes `internal` constructors to another assembly. Handwritten C# inside the domain assembly sits inside the assembly boundary: it can call `internal` constructors and restorers, bypass governed transitions, and declare direct subclasses of C# 15 `closed` types (which only block external assemblies). Even when a project uses `extern module ... impl "..."`, a declared implementation file could also carry extra public helpers, repositories, mutable state, or subclasses unless its declarations are bounded.

## Decision

1. **Make a standalone domain library the default project layout.** `trulic.json` accepts `"layout": "library"` (the default) or `"layout": "in-host"`. An invalid value fails with `TRULIC4023`. Because a workspace owns no host unit (ADR-0050), `"layout"` is per-project: a workspace cannot set `"layout"` (`TRULIC4023`) and members never inherit `"layout"` from a workspace. `trulic init` scaffolds a standalone domain library by default; `trulic init --in-host` writes `"layout": "in-host"`.
2. **Exclude arbitrary C# inputs, friend access, and extra generators from standalone domain libraries.** When `"layout": "library"` is in effect, the compilation accepts only:
   - generated domain code emitted from the project's `.trulic` modules,
   - the actual SDK build infrastructure files emitted into the project's intermediate output folder (target framework attributes, assembly info, implicit global usings, and the generator sentinel, verified against MSBuild's own output paths and syntax shape, admitting only standard SDK assembly metadata attributes and refusing `<InternalsVisibleTo>` or arbitrary assembly attributes), and
   - handwritten C# files explicitly named by this project's own `extern module ... impl "..."` declarations (resolved canonically within the declaring `.trulic` file's directory, refusing directory or file symlinks that escape it).

   Any other C# input — including default-globbed files, explicitly included `<Compile>` files, linked files from outside the folder, handwritten files placed in the intermediate output folder, disallowed assembly attributes such as `<InternalsVisibleTo>`, or non-SDK, non-Trulic Roslyn source generators/analyzers — fails with `TRULIC4024` naming the file or attribute.

   The boundary guards ordinary project shapes: stray or linked files, explicit `<Compile>` items, package generators, and friend attributes. It does not guard against a project author who writes MSBuild targets to inject inputs after Trulic records them. That author controls the build and can set `"layout": "in-host"` or remove the Trulic package just as easily.
3. **Restrict declarations inside declared `extern` implementation files.** In both `"library"` and `"in-host"` layouts, a declared `impl` file keeps all existing purity checks ([ADR-0005](0005-extern-host-implemented-not-host-callable.md), `TRULIC3011`) and must declare only the `public static partial class` for the declaring extern module's functions in that module's emit namespace, containing only:
   - `private static` methods (without `extern`, `unsafe`, or code-generating/native/reflection attributes),
   - `private const` or `private static readonly` fields (constant lookup tables), and
   - `private static` get-only properties.

   Top-level statements, assembly or module attributes, `global using` directives, `using` aliases, conditional compilation (`#if`, `#elif`, `#define`, `#undef`), unrelated types, nested types, C# extension blocks, base type lists, events, static constructors, mutable static fields or properties, `unsafe` modifiers, disallowed attributes at any site (members, parameters, accessors, return values, local functions), and non-private members fail with `TRULIC4025` naming the file and offending declaration. Attributes compare by name, which the ban on `using` aliases keeps sound. The ban on conditional compilation makes `dotnet build`, `trulic compile`, and verification read the same declarations and run the same bodies, whatever symbols the project defines.

   An `impl` path that is absolute or resolves outside the declaring `.trulic` file's folder, through `..` or a symlink, fails with `TRULIC3012` in both commands and both layouts. `dotnet build` also reports `TRULIC3012` when the project does not compile a declared `impl` file, because verification compiles that file and another file could otherwise supply the body that ships.

   `TRULIC4025` owns the declaration shape, so mutable static state, static events, and `unsafe` modifiers move from `TRULIC3011` to `TRULIC4025`: `dotnet build` never runs the purity gate, and one rule needs one owner. `TRULIC3011` keeps what method bodies use: banned APIs, `unsafe` blocks, pointers, `stackalloc`, `fixed`, and zone promotion.
4. **Enforce the boundary as locked errors, each check where its inputs are known.** Both `TRULIC4024` and `TRULIC4025` are non-overridable errors (`TRULIC4006` in `trulic.json`, non-configurable in Roslyn so `NoWarn` and `.editorconfig` cannot silence them).
   - `dotnet build` enforces both. The source generator sees the syntax trees that reach the compiler, and reads build context that MSBuild writes, so the check holds in Debug and Release, with host analyzers disabled (`RunAnalyzers=false` or `TrulicDisableHostAnalyzers=true`), and with `GenerateMSBuildEditorConfigFile=false`.
   - `trulic compile` enforces `TRULIC4025` and `TRULIC3012` on declared `impl` files. It reports `TRULIC4024` only for a project folder without a `.csproj`, where it scans the folder for `.cs` files. With a `.csproj`, only the compiler knows the real inputs (items that targets add, per-framework conditions, SDK symbols), so `dotnet build` owns `TRULIC4024`.
5. **Keep in-host generation available and preserve ADR-0050 rules.** Setting `"layout": "in-host"` allows handwritten host C# beside `.trulic` files in the same assembly (for example, dogfooded toolchain projects or incremental adoption) while keeping the same public construction and restoration rules from ADR-0053 and the same `extern` implementation restrictions (`TRULIC3011`, `TRULIC4025`). Project ownership, direct `references` (`TRULIC2195`, `TRULIC4020`), and cross-project exports (`TRULIC2196`) stay unchanged. Verification remains separate from ordinary `dotnet build` ([ADR-0016](0016-verification-channels-not-dotnet-build.md)).

## Consequences

- Host applications (API, worker, test fixtures, persistence adapters) live in separate projects that reference the standalone domain library through `<ProjectReference>`. Editing a host project does not rebuild the domain assembly.
- Because no arbitrary handwritten C#, extra source generator, or `InternalsVisibleTo` compiles into the standalone domain assembly, internal constructors stay unreachable from host code and no handwritten type can subclass a C# 15 `closed` union or error inside the library assembly.
- Existing projects that compile handwritten C# beside `.trulic` files in the same `.csproj` must either set `"layout": "in-host"` in `trulic.json` or move their `.trulic` modules into a standalone library project and reference it from the host.

## Alternatives rejected

| Option | Outcome |
| --- | --- |
| Enforce the boundary only through MSBuild `<Compile>` item inspection | Rejected. Late-added compile items can diverge from what Roslyn compiles, and MSBuild alone does not inspect `extern impl` or SDK file syntax. Combining MSBuild context (exact SDK outputs, analyzers) with generator syntax inspection covers both. |
| Enforce the boundary through a Roslyn `DiagnosticAnalyzer` | Rejected. Setting `<RunAnalyzers>false</RunAnalyzers>` disables analyzers while letting the build succeed. The source generator always runs during `CoreCompile` (guarded by the generator sentinel from ADR-0054). |
| `trulic compile` evaluates the `.csproj` to find C# inputs | Rejected. Static evaluation misses items that targets add (for example Grpc.Tools), inputs conditioned on one target framework, and SDK symbols, and it needs a working `dotnet` on `PATH`. Each gap made the two commands disagree. The compiler already sees the real inputs. |
| Evaluate `impl` files under the project's `DefineConstants` | Rejected. Each tool would have to reproduce the compiler's symbol set, and verification could run a different body from the one the library ships. No pure domain primitive needs conditional compilation, so `TRULIC4025` refuses it. |
| Inherit `"layout"` from a workspace | Rejected. A workspace owns no host unit and often contains both standalone domain libraries and in-host projects. Inheriting `"in-host"` would silently weaken a newly scaffolded member that omits `"layout"`. |
| Forbid `extern` implementation files in standalone libraries altogether | Rejected. Standard library primitives and pure domain crypto/encoding modules need `extern module ... impl "..."` inside domain libraries. Bounding the allowed declarations (`TRULIC4025`) alongside the purity gate (`TRULIC3011`) keeps pure externs usable without admitting host code or subclasses. |
