# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- **Unified verification runtime** (`Trulic.Verification`, net10.0) — in-process
  executor for verify blocks. Parses, semantic-analyzes, emits C#, compiles
  with Roslyn, loads the resulting assembly, walks each module's
  `__TrulicVerificationManifest`, and reports four-state outcomes
  (`Verified` / `Failed` / `Unverified` / `Refused`) per assertion.
  See [ADR-0002](docs/adr/0002-unified-verification-runtime.md).
- **`trulic compile verify`** — canonical command driving the runtime; exits
  non-zero on compile errors, failed verifications, or unverified outcomes.
- **TRX / JUnit XML exporters** on `compile verify` (`--logger trx`,
  `--logger junit`) for CI integration. Output paths default to
  `trulic-results.trx` / `trulic-results.xml`; override with `--logger-file`.
- **Trulic.Runtime.Verification** namespace: `IVerificationRunContext`,
  `VerifyEntry`, `VerificationContext` (AsyncLocal-backed ambient context
  for branch instrumentation per #42).
- **`BranchSites` enumerator** — shared single source of truth between
  `ComplexityAnalyzer` (for distinct-trace counting) and the emitter (for
  branch instrumentation in future commits). Aligns with `ComputeTCC` by
  construction so the analyzer's required count is always satisfiable.

### Changed (breaking)

- **TRULIC3005 semantic shift**: `InsufficientHappyPathVerification` →
  `InsufficientHappyPathDistinctTraces`. The obligation moved from "count
  verify rows" to "count distinct execution-trace fingerprints" (#42). At
  analyze time the diagnostic fires when the verify-row count is below
  `RequiredDistinctTraces(func)`; the runtime fires it post-execution when
  `distinct(traceHashes) < required`. Migration: functions with redundant
  same-path verify rows must add rows that exercise different paths.
- **xUnit emission removed.** `<TrulicEmitXUnit>` is not introduced. The
  source generator emits only the unified-runtime manifest. CI workflows
  that ran `dotnet test` on emitted xUnit code must switch to
  `trulic compile verify` (optionally with `--logger trx` / `--logger junit`).
  See the [2026-05-27 amendment to ADR-0002](docs/adr/0002-unified-verification-runtime.md).
- **`compile run` removed.** The command now prints a friendly redirect
  pointing at `compile verify` and exits with code 2.

### Removed

- `XUnitTestEmitter.cs` (and the test/snapshot/benchmark code that exercised
  it). Replaced by `ManifestEmitter.cs`.
- `GeneratedTestExecutionTests.cs` — redundant with the unified runtime's
  in-process execution coverage.

## [0.1.0] - 2026-05-21

First public preview.

> **Preview status:** the generated C# ABI, the `Trulic.Runtime` ABI, and the
> `trulic.json` schema may change before v0.2 without a migration path.

### Added

- Trulic language: `pure` / `contextual` functions, `type` / `shape` / `union` /
  `error` / `trait` / `entity` declarations, `check ... rejects` constraints,
  `match` expressions, `with { }` immutable updates, and `table` expressions.
- `verify` blocks — executable assertions compiled into host-language tests.
- Documentation comments (`///`) preserved into generated artifacts; `//`
  comments emitted as side-channel trivia from the lexer.
- Compiler pipeline: Lexer → Parser → semantic analysis → C# code generation,
  with locked diagnostic-code ranges (`TRULIC1xxx`–`TRULIC3xxx`).
- `Trulic.SourceGenerator` — an `IIncrementalGenerator` that compiles `.trulic`
  files at build time.
- `Trulic.Cli` — `compile run` / `compile check`, `init`, and `lsp` commands.
- Language server with diagnostics, go-to-definition, hover, completions, and
  document symbols.
- `Trulic.Runtime` — `Option`, `Result`, `TrulicList`, and `TrulicMap` with a
  pinned public ABI.
- VS Code extension: syntax highlighting and language-server integration.
- Generated, always-current documentation emitted from source.

[Unreleased]: https://github.com/trulic/trulic/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/trulic/trulic/releases/tag/v0.1.0
