
Trulic (from Truth + Logic) is a domain‑focused specification language for expressing business rules and invariants as executable, verifiable logic.
Trulic is not a general‑purpose programming language. It is designed to implement the domain core / kernel of an application: the part that defines what is valid, what transitions are allowed, and how business decisions are derived from inputs.
Trulic is a Domain-Specific Language (DSL) for modeling domain complexity. Verification blocks are executable assertions that prevent business‑logic drift.
Trulic generates always up to date documentation from the source.

- The repository includes a VS Code syntax-highlighting extension in `vscode-extension/`; keep it up to date with language and grammar changes
- Keep descriptions concise, avoid verbosity
- Do not create examples for everything, prefer fewer examples with better descriptions
- Do not mention older versions or iterations
- Do not mention alternatives that were considered
- Do not create inconsistencies
- Do not review examples for absolute correctness, they are primarily used to show the syntax, capabilities and how to verify.

## Compiler

- The compiler lives in `src/` with these projects:
  - `Trulic.Runtime` — Option, Result, TrulicList, TrulicMap (used by generated code)
  - `Trulic.Compiler` — Lexer, Parser (Superpower), AST, Analysis, Code Gen, Test Gen
  - `Trulic.SourceGenerator` — IIncrementalGenerator wrapper (must target netstandard2.0)
  - `Trulic.Cli` — Spectre.Console CLI (`compile run/check`, `init`, `lsp`)
  - `Trulic.Compiler.Tests` — Fast unit tests (no file I/O)
  - `Trulic.Compiler.Tests.E2E` — Full pipeline tests on real .trulic files
  - `Trulic.Benchmarks` — BenchmarkDotNet with [MemoryDiagnoser]
- Targets .NET 10 with C# 14, warnings-as-errors, and analyzers enabled via `Directory.Build.props`
- Tests requiring unsupported parser syntax are marked `[Fact(Skip = "Requires v0.2: ...")]` with milestone reason

## Parser

- Uses Superpower combinators operating on `Token` streams produced by the Lexer (not raw chars)
- A bridge in `TokenStream.cs` converts Lexer output (`IReadOnlyList<Token>`) to Superpower's `TokenList<TokenKind>` via `ParseContext` thread-local for original token access
- All `static readonly` parser fields **must** use `Parse.Ref(() => ...)` for lazy initialization — static constructor ordering causes NullReferenceException otherwise
- `ParserExtensions.cs` provides Pidgin-equivalent combinators missing from Superpower: `Before()`, `IgnoreMany()`, `SeparatedAndOptionallyTerminated()`, `Optional()` returning `Maybe<T>`
- Parser is the performance bottleneck (~93% of pipeline time); if optimization is needed, target the parser first

## Analyzer suppressions

- Runtime: CA1716, CA1715 — `Option` and `Result<T, E>` are intentional domain names matching Trulic language constructs
- Compiler: CA1305, CA1310, CA1720 — code gen emits C# source text, not locale-sensitive user-facing strings
- Test/Benchmark projects: CA1707, CA1861, CA1822 — test naming conventions, inline test data, xUnit instance methods

## Agent skills

### Issue tracker

Issues live in `trulic/trulic` on GitHub, accessed via the `gh` CLI. See `docs/agents/issue-tracker.md`.

### Triage labels

Canonical triage role names, with `needs-info` mapped to the existing `needs-detail` label. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context layout — one `CONTEXT.md` and `docs/adr/` at the repo root. See `docs/agents/domain.md`.
