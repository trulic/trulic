---
status: accepted
date: 2026-12-15
---

# ADR-0055: Standalone Domain Library Boundary

Related: #1774, #1776, #1759. Extends [ADR-0050](0050-projects-references-and-workspaces.md). Links [ADR-0053](0053-domain-governance-explicit-restoration-and-living-docs.md) and [ADR-0054](0054-net11-csharp15-closed-hierarchies.md).

## Context

Under [ADR-0050](0050-projects-references-and-workspaces.md), one `trulic.json` compiles to one host unit — in .NET, one assembly built by the `.csproj` in its folder. When an API and a worker share a governed domain model ([ADR-0053](0053-domain-governance-explicit-restoration-and-living-docs.md)) with closed hierarchies ([ADR-0054](0054-net11-csharp15-closed-hierarchies.md)), placing the `.trulic` modules in a separate `.csproj` lets both hosts reference one assembly and the same public API.

An ordinary .NET project, however, compiles any `.cs` file in its folder or any file added through explicit or linked `<Compile>` items. Handwritten C# inside the domain assembly sits inside the assembly boundary: it can call `internal` constructors and restorers, bypass governed transitions, and declare direct subclasses of C# 15 `closed` types (which only block external assemblies). Even when a project uses `extern module ... impl "..."`, a declared implementation file could also carry extra public helpers, repositories, or subclasses unless its declarations are bounded.

## Decision

1. **Make a standalone domain library the default project layout.** `trulic.json` accepts `"layout": "library"` (the default) or `"layout": "in-host"`. An invalid value fails with `TRULIC4023`. Like other non-path settings under ADR-0050, a workspace member inherits `layout` from its workspace unless it sets `layout` itself. `trulic init` scaffolds a standalone domain library by default; `trulic init --in-host` writes `"layout": "in-host"`.
2. **Exclude arbitrary C# inputs from standalone domain libraries.** When `"layout": "library"` is in effect, the compilation accepts only:
   - generated domain code emitted from the project's `.trulic` modules,
   - required SDK build infrastructure emitted into the project's intermediate output folder (assembly attributes, assembly info, implicit global usings, and the generator sentinel, verified by both path containment and syntax shape), and
   - handwritten C# files explicitly named by this project's own `extern module ... impl "..."` declarations (resolved canonically within the declaring `.trulic` file's directory).

   Any other C# input — including default-globbed files, explicitly included `<Compile>` files, linked files from outside the folder, and arbitrary files placed in the intermediate output folder — fails with `TRULIC4024` naming the file.
3. **Restrict declarations inside declared `extern` implementation files.** A declared `impl` file keeps all existing purity checks ([ADR-0005](0005-extern-modules-and-purity-gate.md), `TRULIC3011`) and must declare only the `public static partial class` for the declaring extern module's functions in that module's emit namespace, with `private static` implementations, private static helpers, and private `const` or `static readonly` tables. Top-level statements, assembly or module attributes, `global using` directives, unrelated types, nested types, C# extension blocks, base type lists, and non-private members fail with `TRULIC4025` naming the file and offending declaration.
4. **Enforce the boundary in both `dotnet build` and `trulic compile` as locked errors.** Both `TRULIC4024` and `TRULIC4025` are non-overridable errors (`TRULIC4006` in `trulic.json`, non-configurable in Roslyn so `NoWarn` and `.editorconfig` cannot silence them). Enforcement runs in the source generator and in `trulic compile`, so it holds in both Debug and Release builds even when host analyzers are disabled (`RunAnalyzers=false` or `TrulicDisableHostAnalyzers=true`).
5. **Keep in-host generation available and preserve ADR-0050 rules.** Setting `"layout": "in-host"` allows handwritten host C# beside `.trulic` files in the same assembly (for example, dogfooded toolchain projects or incremental adoption) while keeping the same public construction and restoration rules from ADR-0053. Project ownership, direct `references` (`TRULIC2195`, `TRULIC4020`), and cross-project exports (`TRULIC2196`) stay unchanged. Verification remains separate from ordinary `dotnet build` ([ADR-0016](0016-verification-channels-not-dotnet-build.md)).

## Consequences

- Host applications (API, worker, test fixtures, persistence adapters) live in separate projects that reference the standalone domain library through `<ProjectReference>`. Editing a host project does not rebuild the domain assembly.
- Because no arbitrary handwritten C# compiles into the standalone domain assembly, internal constructors stay unreachable from host code and no handwritten type can subclass a C# 15 `closed` union or error inside the library assembly.
- Existing projects that compile handwritten C# beside `.trulic` files in the same `.csproj` must either set `"layout": "in-host"` in `trulic.json` or move their `.trulic` modules into a standalone library project and reference it from the host.

## Alternatives rejected

| Option | Outcome |
| --- | --- |
| Enforce the boundary only through MSBuild `<Compile>` item inspection | Rejected. Custom targets, `<EnableDefaultCompileItems>false</EnableDefaultCompileItems>`, or late-added compile items can diverge from what the compiler receives, and MSBuild does not inspect `extern impl` syntax. Enforcing inside the source generator inspects the exact syntax trees compiled by Roslyn, even with host analyzers off. |
| Enforce the boundary through a Roslyn `DiagnosticAnalyzer` | Rejected. Setting `<RunAnalyzers>false</RunAnalyzers>` disables analyzers while letting the build succeed. The source generator always runs during `CoreCompile` (guarded by the generator sentinel from ADR-0054). |
| Put the layout flag in `.csproj` instead of `trulic.json` | Rejected. `trulic compile` does not evaluate MSBuild (ADR-0050). Keeping `"layout"` in `trulic.json` lets `dotnet build` and `trulic compile` enforce the same boundary and maps cleanly to non-.NET targets later. |
| Forbid `extern` implementation files in standalone libraries altogether | Rejected. Standard library primitives and pure domain crypto/encoding modules need `extern module ... impl "..."` inside domain libraries. Bounding the allowed declarations (`TRULIC4025`) alongside the purity gate (`TRULIC3011`) keeps pure externs usable without admitting host code or subclasses. |
