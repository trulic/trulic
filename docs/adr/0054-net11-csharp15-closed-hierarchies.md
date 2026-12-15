---
status: accepted
date: 2026-12-15
---

# ADR-0054: .NET 11 SDK, C# 15 Consumer Floor, and Closed Union Hierarchies

Related: #1772, #1759, #1774. Extends ADR-0002 and ADR-0053.

## Context

Prior to v0.4, Trulic targeted .NET 10 (C# 14) and emitted named `union` and `error` declarations as `abstract record` (or `abstract class` for governed unions under ADR-0053). A C# consumer writing a `switch` over every declared variant still needed a fallback `_` arm to silence `CS8509`, so adding a new case in Trulic failed to break consumer switches at compile time. External hosts could also attempt to subclass a non-governed union record through its synthesized protected record copy constructor without a closed-hierarchy error.

With the stable .NET 11 SDK and C# 15, C# supports `closed` types (`IsClosedTypeAttribute`), giving exhaustive consumer switches (`CS8509` when a case is added) and compile-time rejection of external direct subclasses (`CS9382`, including via the protected record copy constructor). However, supporting both C# 14 and C# 15 consumers simultaneously would require maintaining dual emission modes, polyfills in consumer assemblies, and split Roslyn versions where `CS8509`/`CS9382` silently stop working on older consumers.

## Decision

1. **Require .NET 11 SDK and C# 15 across the toolchain and consumers.** The CLI, LSP, verification runtime, testing framework, CI/release workflows, `trulic init` template, and consuming .NET projects target `net11.0` with C# 15 and aligned Roslyn (`5.12.0`). The source generator's MSBuild props fail the build before `CoreCompile` if the active .NET SDK is below 11.0, `TargetFramework` is below `net11.0`, or `LangVersion` is pinned below C# 15, so an older host cannot silently skip the generator with `CS9057` and build without generated domain code.
2. **Preserve `netstandard2.0` only for the Roslyn analyzer/generator build graph.** `Trulic.Runtime`, `Trulic.Compiler`, `Trulic.SourceGenerator`, and `Trulic.Analyzers` remain `netstandard2.0` assemblies compiled with C# 15 because Roslyn requires `netstandard2.0` analyzer/generator hosts. `Trulic.Compiler` carries an internal `IsClosedTypeAttribute` polyfill under `!NET11_0_OR_GREATER` so its checked-in stage-0 bootstrap snapshots compile on `netstandard2.0`.
3. **Emit C# 15 `closed` hierarchies for named unions, errors, transition commands, and rejection unions.**
   - Non-governed named `union`, `error`, transition `Command`, and rejection unions emit as `public closed record` (implicitly abstract in C# 15; `CS9384` forbids writing `abstract` beside `closed`).
   - Governed named unions (those with a `transitions` block, ADR-0053) emit as `public closed class`, preserving the absence of a synthesized record copy constructor while still giving consumers exhaustive `switch` coverage (`CS8509`) and external-subclass rejection (`CS9382`). Construction and restoration rules (ADR-0053) remain independent of switch coverage.
4. **Retain the existing type-union wrapper representation.** Unions with type cases keep their existing `readonly struct` / `sealed class` wrapper until native C# 15 `union` declarations pass full parity for defaults, conversions, equality, parsing, and JSON serialization.
5. **Preserve host-supplied Decimal values on .NET 11.** Running the four-cell numeric upgrade matrix confirmed that .NET 11 adds four IEEE-754 numeric types (`BFloat16`, `Decimal32`, `Decimal64`, `Decimal128` — rejected dynamically by exact JSON options) and changes `(decimal)double` to exact rounding; Trulic continues to preserve the exact `Decimal` bits a host supplies without inferring prior float provenance.

## Consequences

- Breaking change: adopters and contributors require the .NET 11 SDK and `net11.0` / C# 15 consumers; older .NET hosts are not supported for v0.4.
- Consumer `switch` expressions over named unions and errors need no `_` fallback arm and fail with `CS8509` (under warnings-as-errors) whenever a new case is added.
- External direct subclasses of generated unions and errors fail with `CS9382`, including attempts that call the protected record copy constructor. Because C# 15 still allows subclasses inside the declaring assembly, excluding arbitrary handwritten C# from the domain assembly (#1776) remains necessary to prevent internal subclasses from breaking consumer exhaustiveness.

## Alternatives

| Option | Outcome |
| --- | --- |
| Keep `.NET 10` / C# 14 consumer support with feature-probed fallback to `abstract record` and emitted `IsClosedTypeAttribute` polyfills | Rejected. Consumers on `.NET 10` lose `CS8509` and `CS9382` while assuming closed semantics, and dual Roslyn/emission modes add maintenance complexity early in v0.4. |
| Emit native C# 15 `union` declarations for type-case unions immediately | Rejected. Native `union` declarations need separate verification for defaults, conversions, equality, parsing, and JSON parity before replacing the existing wrapper. |
| Rely on Roslyn warning `CS9057` when an older SDK runs the generator | Rejected. `CS9057` is a warning by default and lets the build exit 0 with zero generated Trulic files; an explicit MSBuild target fails early and loudly. |
