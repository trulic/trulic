# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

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
