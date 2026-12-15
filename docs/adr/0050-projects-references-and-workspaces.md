---
status: accepted
date: 2026-12-12
---

# Projects, references and workspaces

## Context

`trulic compile` and the language server compiled one system: every `.trulic` file under the first `trulic.json` at or above the folder they run in. `Trulic.SourceGenerator` compiled, in each `.csproj`, only the files under that project's folder. When a module in one folder imported a module in another folder, `trulic compile` accepted it and `dotnet build` failed. The two tools did not compile the same module set, and nothing in `trulic.json` said which modules belong together.

The output of a Trulic compile is a host unit: today one .NET assembly. A later TypeScript, Rust or WebAssembly target has the same shape: an npm package, a crate, a wasm module. Each links to other units and reaches only what they export. The model must not depend on .NET.

## Decision

**A project is one compilation unit.** A project is one `trulic.json` and the `.trulic` files under its folder, less the files its `exclude` globs match and the folders of other projects. A project compiles to one host unit. `trulic compile`, the language server and the host build compile the same module set for it. In .NET, one project is one `.csproj` with the `trulic.json` in its folder.

**A reference names another project.** `"references": ["../Billing"]` lists the folders of the projects whose modules this project imports. The references form a directed graph with no cycle.

- A module can import a module of its own project or of a project it references directly. An import of a module that only a reference of a reference holds is an error, which names the reference to add.
- Across a project, a module reaches only a declaration that its own unit exports: a declaration that is not `private`, and not a bare (library-internal) `extern`. These are the declarations that emit as `public` C#, an `export` in TypeScript or `pub` in Rust. Any other reference across a project is an error.
- A referenced project is a read-only input. The compile of a project reads the modules of its references to resolve names. It does not report their diagnostics, verify their claims, measure their mutants or render their docs; the compile of the referenced project does that. The compile analyzes each reference with that reference's own settings. If a reference does not analyze clean, the compile reports one error that names the reference, and no `diagnostics` entry lowers that error.
- Each project resolves the identity of its modules with its own `module_names`, and its modules emit under its own `namespace_prefix`.
- In the host build, a project emits code only for its own modules. Its emitted code reaches a referenced unit only through that unit's exported surface.

**The host binding agrees with `references`.** `references` is the source of truth, because it does not depend on a target. Each target binds it to its own link: in .NET, a `<ProjectReference>` from the `.csproj` to the `.csproj` of the referenced project. The source generator reports a difference between the two lists (`TRULIC4020`), an error that neither `diagnostics` nor `NoWarn` lowers. A `<ProjectReference>` with `ReferenceOutputAssembly="false"`, such as one that loads a project as an analyzer, links no types, so it is not a reference.

- The build gives the generator the `.trulic` files and the `trulic.json` of each referenced project, also the projects it reaches through other projects. The generator opens the project by the rules the CLI uses, so both report the same findings for it. A reference that the build does not give is `TRULIC4015`.
- The build also gives the generator up to three `trulic.json` files above each of these folders, so a member finds the workspace that lists it.
- A `.csproj` whose folder holds no `trulic.json` keeps the layout before this decision: the `trulic.json` above it gives the settings, and the generator compiles the files under the `.csproj` folder.

**A workspace orchestrates projects.** A `trulic.json` with `"projects": ["src/Billing", "src/Orders"]` is a workspace. A workspace owns no `.trulic` file. A `.trulic` file under the workspace folder and outside every member is an error.

- A member inherits the workspace's settings. A map (`diagnostics`, `trackers`) merges entry by entry, and the member's entry wins. Any other key the member writes replaces the workspace's value. `exclude`, `references` and `projects` do not inherit.
- A member opened from its own folder finds the workspace above it that lists it, also when the member is a repository of its own.
- `trulic compile` and `trulic compile fix` in the workspace folder compile every member in the order of the references.
- The language server opens the `trulic.json` of its folder by the rules the CLI uses. In a workspace folder, it holds every member, and it analyzes each member with that member's references and settings. A file reports what `trulic compile` in the folder of its member reports. The server reads a referenced project that it does not own to resolve names. It does not report, verify or measure that project.
- A workspace compile writes one `docs/generated/` under the workspace folder: the docs of all members, the edges between their declarations and one trust report. It writes no docs under the members. Each member's docs are built from that member's own run and settings, as the member's own compile builds them, and then merged. The workspace's `docs` settings decide the formats, and each module names the member that declares it. A module name is unique across the members and the projects they reference (`TRULIC2060`), because the docs and the language server know a module by its name. Two members that link one tracker prefix to different URLs is `TRULIC4021`.
- A workspace compile writes one set of `--report` files. An error of the workspace fails them and refreshes the docs to report the failed build, its diagnostics, and any unavailable modules (#939). Each member keeps its own mutation baseline.

**Nesting.** A second `trulic.json` below a project is `TRULIC4013`, unless an `exclude` glob matches it or a workspace above lists both as members. A `trulic.json` with neither key is a project with no references, as before this decision.

This keeps [ADR-0016](0016-verification-channels-not-dotnet-build.md) and [ADR-0042](0042-an-unproven-landing-does-not-build.md): `dotnet build` stays fast and runs no solver, and `trulic compile` and the language server stay the gates.

## Alternatives rejected

- **Derive the references from the `.csproj`.** The `.csproj` is a .NET file. A TypeScript target has none, and `trulic compile` would have to read MSBuild. The generator checks the two lists agree instead.
- **One system per repository, with folders as units.** This is the model before this decision. A unit boundary that no file states cannot be checked, and the host build already draws one per `.csproj`.
- **Reference a project's compiled output instead of its sources.** A metadata file per unit would let a reference skip the analysis of its sources. It needs a stable format for the analysis facts that Trulic does not have yet. The sources are the input until it does.
- **Transitive imports.** C# lets an assembly use the types of a reference's references. An explicit list shows each unit's dependencies in one place and maps to every target.

## Consequences

- A project that imports another project's module must list it in `references`, and a .NET project needs the matching `<ProjectReference>`.
- An adopter whose repository root holds one `trulic.json` keeps one project. Splitting it into members is a choice, not a requirement.
- `trulic init --workspace` writes a workspace whose `projects` are the folders below that hold a `trulic.json`. `trulic init` in a folder below a workspace that does not list it says to add the folder to `projects`.
- This repository is a workspace. Its members are the public `examples/`, `stdlib/` and `patterns/`, and the dogfooded projects under `src/`, each with its own `trulic.json` and mutation baseline. `examples/` also holds a `.csproj`, so the dogfood gate (ADR-0025) builds it as an adopter's build does.
- A compile of a project analyzes its references' sources too. The cost grows with the size of the references, not with their verification.
- In the host build, a member finds its workspace only when the workspace's `trulic.json` is one of the three above the member's folder.
- A workspace compile writes every member's mutation results to the workspace folder too, and the language server opened in a workspace folder reads that file. Its mutation progress shows the member being measured. The language server hashes and measures each declaration in its own project with that project's references, as `trulic compile` in the member's folder does, so the rows of another member that calls it do not judge it.
- Extended by [ADR-0055](0055-standalone-domain-library-boundary.md): projects default to `"layout": "library"` (a standalone domain library that excludes undeclared C# inputs and unrelated declarations in `extern` implementation files) while keeping `"layout": "in-host"` available.
