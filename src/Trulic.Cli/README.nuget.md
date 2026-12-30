# Trulic CLI

**Trulic** (from _Truth + Logic_) is a domain-focused specification language for expressing business rules and invariants as executable, verifiable logic.

Trulic is **not** a general-purpose programming language. It implements the **domain core / kernel** of an application: what is valid, what transitions are allowed, and how business decisions are derived from inputs.

## Installation

Requires [.NET 11 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet tool install --global Trulic.Cli
```

## Usage

Every command acts on the whole system: the folder of the first `trulic.json` at or above the current folder, and every `.trulic` file under it. `trulic init` creates one.

```bash
# Build the system: run every verification through the unified runtime
# (ADR-0002) and render its docs into docs/generated
trulic compile

# Write TRX / JUnit XML and Cobertura coverage for CI integration
trulic compile --report trx=results.trx --report cobertura=coverage.xml

# Write each diagnostic and its fixes as JSON for a review tool or an agent
trulic compile --report diagnostics=diagnostics.json

# Export checked Z3 proof artifacts for verified proof claims
trulic compile --report proofs=proof-artifacts

# Apply the automatic fixes and the formatter; --check only reports
trulic compile fix --check

# Preview the upgrade from 0.4 with the 0.5 CLI
trulic migrate --from 0.4 --to 0.5

# Report the evidence that a build lost against an accepted one
trulic compare accepted/docs.json docs/generated/docs.json

# Bind the package of a domain library to the docs of its exact rules
trulic release bin/Release/Orders.Domain.1.2.0.nupkg

# Print what a diagnostic code means and how to correct it
trulic explain TRULIC3020

# Read a short guide to the language, without a project or a network
trulic guide
trulic guide traps

# Start the language server (used by editor integrations)
trulic lsp
```

## Documentation

Full documentation, examples, and the language reference are available in the [Trulic repository](https://github.com/trulic/trulic):

- [Getting Started](https://github.com/trulic/trulic/blob/main/docs/guide/getting-started/README.md)
- [Usage Guide](https://github.com/trulic/trulic/blob/main/docs/guide/README.md)
- [Language Reference](https://github.com/trulic/trulic/blob/main/docs/language-reference.md)
- [Architecture & Tooling](https://github.com/trulic/trulic/blob/main/docs/architecture.md)

## License

MIT — see [LICENSE](https://github.com/trulic/trulic/blob/main/LICENSE).
