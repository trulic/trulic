# Trulic CLI

**Trulic** (from _Truth + Logic_) is a domain-focused specification language for expressing business rules and invariants as executable, verifiable logic.

Trulic is **not** a general-purpose programming language. It implements the **domain core / kernel** of an application: what is valid, what transitions are allowed, and how business decisions are derived from inputs.

## Installation

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet tool install --global Trulic.Cli
```

## Usage

```bash
# Compile .trulic files and emit C# source + tests
trulic compile run --input ./domain --output ./Generated

# Parse and analyze without emitting code
trulic compile check --input ./domain

# Initialize a new Trulic project
trulic init

# Start the language server (used by editor integrations)
trulic lsp
```

## Documentation

Full documentation, examples, and the language reference are available in the [Trulic repository](https://github.com/trulic/trulic):

- [Getting Started](https://github.com/trulic/trulic/blob/main/docs/getting-started.md)
- [Usage Guide](https://github.com/trulic/trulic/blob/main/docs/usage-guide.md)
- [Language Reference](https://github.com/trulic/trulic/blob/main/docs/language-reference.md)
- [Architecture & Tooling](https://github.com/trulic/trulic/blob/main/docs/architecture.md)

## License

MIT — see [LICENSE](https://github.com/trulic/trulic/blob/main/LICENSE).
