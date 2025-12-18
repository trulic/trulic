# Architecture & Tooling

The Trulic compiler is built as a **.NET Source Generator**.

## 1. Compiler Stack

1. **Frontend (Parsing)**: Uses **Pidgin** to parse `.trulic` files into a custom AST.
2. **Middleend (Interpreter & Analysis)**:
   - **Verification**: Executes all `scenario` blocks in-memory during the build.
   - **Adversarial Fuzzing**: Generates random inputs to stress-test pure functions.
3. **Backend (Generation)**: Uses **Roslyn SyntaxFactory** to emit safe C# code.

## 2. Interoperability

Trulic creates a "Functional Core" within an "Imperative Shell".

## 3. Exposure Pattern (Facade & Implicit Entry)

To satisfy both performance and usability, the Source Generator emits code in a "Dual Exposure" pattern.

1. **Static Core (Performance)**: The implementation resides in a `public static partial class`.
2. **Interface Facade (Ergonomics)**: The generator emits an interface and default implementation that serves as the **Implicit Entry Point**.
   - **Mechanism**: Methods in the Facade accept raw C# types (e.g., `string`) or Trulic types. Raw inputs are wrapped and passed to the core, where **Input Guards** resolve their validity safely.

```csharp
// Generated Interface Facade
public interface IOrderProcessing {
    // Allows calling with raw "12345" string; Input Guards inside core handle validation.
    Result<Order, OrderError> CreateOrder(string zip, string name);
}
```

## 4. Serialization & Persistence

Trulic treats serialization as a high-risk boundary. The compiler generates artifacts to ensure data integrity at rest.

- **JsonConverters**: Custom `System.Text.Json` converters are generated for all Aliases and Shapes. They enforce validation during deserialization, throwing standard `JsonException` if invariants are violated.
- **Persistence Hooks**: For document stores (e.g., RavenDB), Trulic generates `Validate()` extensions that must be hooked into the database `OnLoad` lifecycle event. This prevents "Invalid Objects" (which bypass constructors via reflection) from existing unchecked within the application memory.
