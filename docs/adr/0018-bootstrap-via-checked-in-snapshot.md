# ADR-0018: Bootstrap Trulic-in-the-compiler via a checked-in stage-0 snapshot

## Status

Accepted

## Context

Dogfooding (AGENTS.md) wants toolchain decision logic written in Trulic.
Downstream projects (`Trulic.Verification`, `Trulic.Lsp`, `Trulic.Cli`)
consume `Trulic.SourceGenerator` as a build-time analyzer. The trio the
generator is built from — `Trulic.Compiler`, `Trulic.Runtime`,
`Trulic.SourceGenerator` — cannot: the generator bundles the compiler, so
applying it to the compiler is a circular build ("you need the compiler to
build the compiler").

Mature self-hosting compilers solve this with a **previous-version
bootstrap**: Roslyn builds C# with the previously shipped Roslyn package.
Trulic will do the same once released packages exist on a feed, but that
path needs a published version to exist first, adds a network dependency to
every build, and constrains compiler-internal modules to the *previous*
release's language surface.

## Decision

Compiler-internal `.trulic` modules ship with their generated C# **checked
in** as a stage-0 snapshot, compiled as ordinary sources:

- The module lives next to the code it serves (e.g.
  `src/Trulic.Compiler/Config/ConfigSeverityPolicy.trulic`); its emission
  lands in `src/Trulic.Compiler/Generated/*.g.cs` and is committed.
- `BootstrapSnapshotTests` re-emits every compiler-internal module through
  `CodeGenPipeline.EmitProject` — the same orchestration the source
  generator uses — and fails on any drift between source and snapshot,
  including stale files from renamed modules. `UPDATE_GOLDENS=1`
  regenerates, and it is the only regenerator: `compile emit` was removed
  by #922, which made `trulic compile` the one build and left no command
  that writes C# to disk. The regenerator is the toolchain built from
  the same tree: the previous build's compiler emits the next build's
  stage-0, which is exactly the classic bootstrap loop with the snapshot as
  the committed intermediate.
- The modules' verify blocks execute in CI through the verification-corpus
  tests (with the 100% source-coverage bar), and the files sit under the
  formatting and Trulic-coverage CI gates like every other dogfooded module.
- Emitted code must stay consumable by a netstandard2.0 host: the
  `DateOnly`/`TimeOnly` coercion helpers are spliced into
  `__TrulicParseSupport` only for modules that use `Date`/`Time` fields, so
  compiler-internal modules simply avoid those types.

## Consequences

- The compiler trio can dogfood pure decision logic today, with no
  published-package or network dependency, and the snapshot diff appears in
  review alongside the `.trulic` change that caused it.
- Reviewers see generated code in the tree; the `Generated/` path and the
  file headers mark it, and the staleness gate guarantees it is never
  hand-edited drift.
- Compiler-internal modules are compiled by the current tree's emitter, so
  they may use current language features — no previous-release language
  constraint.
- When published packages exist, the trio can graduate to a Roslyn-style
  package bootstrap (a pinned `Trulic.SourceGenerator` N-1 as an analyzer
  `PackageReference`); the snapshot mechanism remains useful for the first
  build of any new feed and as the offline fallback. That migration is a
  build-plumbing change only — the modules and adapters do not move.
