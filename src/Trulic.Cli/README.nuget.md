# Trulic CLI

**Trulic** (from _Truth + Logic_) is a domain-focused specification language for expressing business rules and invariants as executable, verifiable logic.

Trulic is **not** a general-purpose programming language. It implements the **domain core / kernel** of an application: what is valid, what transitions are allowed, and how business decisions are derived from inputs.

## Installation

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet tool install --global Trulic.Cli
```

## Usage

Every command acts on the whole system: the folder of the first `trulic.json` at or above the current folder, and every `.trulic` file under it. `trulic init` creates one.

```bash
# Run all verifications through the unified runtime (ADR-0002)
trulic compile verify

# Emit TRX / JUnit XML for CI integration
trulic compile verify --logger trx
trulic compile verify --logger junit

# Export checked Z3 proof artifacts for verified proof claims
trulic compile verify --proof-artifacts ./proof-artifacts

# Parse and analyze without executing verifications
trulic compile check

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
