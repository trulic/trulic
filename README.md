# Trulic

**Status**: Architecture Lock (Targeting .NET / C#)

A pure, contract-driven specification language designed for narrative readability and rigid logical guarantees. The name derives from **Truth + Logic**.

## Documentation

- [Language Specification](docs/specification.md) - The core language rules, types, and execution model.
- [Architecture & Tooling](docs/architecture.md) - Compiler implementation, C# interoperability, and serialization.
- [Roadmap](docs/roadmap.md) - Future features and considerations.

## Core Principles

- **Total Purity**: All logic defined in Trulic is pure. Functions are deterministic and side‑effect free.
- **Contract‑First**: Behavior is defined via explicit preconditions (`check`) and data invariants (`rules`).
- **Verified Builds**: Scenarios are **compiler assertions**. If a scenario fails, the project fails to compile.
- **Logic Completeness**: Decision-point coverage and scenario obligations ensure public contracts are fully specified.
- **No Traps**: Execution never crashes. Arithmetic overflows and implicit conversions are handled safely.
- **Null-Free Core**: `null` does not exist. Missing data is modeled via `Option<T>`.
- **Explicit Capabilities**: System capabilities (time, IDs, randomness) are explicitly declared, not globally available.

## Example

```trulic
module Examples.OrderProcessing

type Email: String check value.contains("@") else InvalidEmail

shape Order {
  id: Uuid
  total: Money
  items: List<LineItem>
}

pure CreateOrder(
  email: Email,
  cart: List<LineItem>
): Result<Order, OrderError> {
  // Logic here...
}

scenario "Happy Path" {
  given StandardOrder
  when created = CreateOrder email "bob@example.com" cart [item1]
  then created.status == OrderStatus.Draft
}
```
