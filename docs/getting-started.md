# Getting Started

> [Back to README](../README.md)

## What is Trulic?

**Trulic** (from _Truth + Logic_) is a **domain-focused specification language** for expressing business rules and invariants as executable, verifiable logic.

Trulic is **not** a general-purpose programming language. It implements the **domain core / kernel** of an application: what is valid, what transitions are allowed, and how business decisions are derived from inputs. The output is host-language code (e.g., C#), embedded inside a larger application that provides infrastructure, I/O, persistence, and orchestration.

Most business logic is expressed as `pure` functions. When controlled access to system data is required (such as a frozen "now" time, a correlation ID, or deterministic randomness), Trulic provides `contextual` functions with explicitly declared capabilities.

## Quick Example

```trulic
module Commerce.Orders

rationale {
  Order submission follows a strict state machine to ensure
  payment is collected before fulfillment. Draft orders can
  be submitted once all validation passes.
}

type Email: String
  check value.contains("@")
  rejects InvalidEmail

union OrderStatus {
  Draft
  Submitted
  Paid
}

shape Order {
  Id: Uuid
  Email: Email
  Status: OrderStatus

  example Standard {
    Id: "11111111-1111-1111-1111-111111111111"
    Email: "test@example.com"
    Status: Draft
  }
}

shape User {
  Id: Uuid
  Role: String

  example Standard {
    Id: "22222222-2222-2222-2222-222222222222"
    Role: "Customer"
  }
}

pure Submit(order: Order, by: User): Order rejects OrderError
  verify "Order Submission" {
    // Success case - implicit Ok() unwrapping
    (Order.Standard, User.Standard) == Order.Standard with { Status: Submitted }

    // Error case - using rejects operator
    (Order.Standard with { Status: Submitted }, User.Standard) rejects InvalidStateTransition
  }
{
  match order.Status {
    Draft => return order with { Status: Submitted }
    _     => reject InvalidStateTransition
  }
}
```

**Key concepts shown:**

- **`type Email`** — a constrained alias that validates at construction
- **`union OrderStatus`** — a closed set of mutually exclusive states
- **`shape Order`** — a domain record with an attached `example` for test data
- **`pure Submit`** — a pure function with an inline `verify` block proving both the success path and error path
- **`with { Status: Submitted }`** — immutable update syntax

## IDE Integration

The VS Code extension provides full language server support:

- **Diagnostics** — syntax and semantic errors appear inline as you type
- **Go-to-definition** — jump to shape, type, function, and module declarations
- **Hover documentation** — see type signatures and doc comments on hover
- **Document symbols** — outline view of shapes, unions, functions, and tags
- **Completions** — context-aware suggestions for keywords, types, and functions
- **Semantic tokens** — rich syntax highlighting beyond TextMate grammar

### Setup

1. Install the extension from `vscode-extension/` (press `F5` for dev host, or install the `.vsix`)
2. Ensure `trulic` is on your PATH, or set `trulic.lspPath` in VS Code settings
3. Open any `.trulic` file — the language server starts automatically

### Language Server

The language server runs via `trulic lsp` over stdio. Any editor supporting LSP can connect:

```bash
# Start the language server (editors call this automatically)
dotnet run --project src/Trulic.Cli/Trulic.Cli.csproj -- lsp
```

### Developing the Extension

The extension uses esbuild for fast builds and supports hot-reload workflows. See [`vscode-extension/README.md`](../vscode-extension/README.md) for setup and development instructions.

## Running the Compiler

Trulic ships as a .NET CLI tool. Requires .NET 10 SDK.

```bash
# Compile and emit C# source and test files
dotnet run --project src/Trulic.Cli/Trulic.Cli.csproj -- compile run --input ./domain --output ./Generated

# Parse and analyze without emitting code
dotnet run --project src/Trulic.Cli/Trulic.Cli.csproj -- compile check --input ./domain

# Initialize a new project
dotnet run --project src/Trulic.Cli/Trulic.Cli.csproj -- init
```

## Curated Examples

The repository includes focused examples in the `examples/` directory:

- `examples/Shared.trulic` — shared aliases used by other modules via imports
- `examples/Core.trulic` — core modeling patterns (traits, transitions, deep updates, decision table, division/rounding)
- `examples/EventsAndProjections.trulic` — write-side event emission and read-side projections
- `examples/Governance.trulic` — typed tags, governance metadata, and sanitization boundaries
- `examples/AdvancedPatterns.trulic` — contextual capabilities, generic envelopes, and bytes usage

## Next Steps

- [Language Reference](language-reference.md) — full syntax and type system specification
- [Design Philosophy](design-philosophy.md) — core principles and design decisions
- [Architecture & Tooling](architecture.md) — compiler pipeline and host integration
- [Roadmap](../ROADMAP.md) — version plan and future directions
