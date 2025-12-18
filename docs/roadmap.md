# Future Considerations & Roadmap

The following capabilities are architected for future inclusion.

## 1. WASM Support

Trulic aims for universal logic reuse via the **WASM Component Model**.

## 2. Workflows (Process Definitions)

Defining long-running processes (Sagas) declaratively.

- **Mechanism**: State Machines where transitions are triggered by Time (Wait 3 Days) or Events.
- **Implementation**: Trulic defines the Graph (States/Transitions). The runtime compiles this to a format consumable by Temporal, Azure Durable Functions, or MassTransit.

## 3. Data Requests (The Effect Pattern)

Asking for data without performing I/O.

- **Mechanism**: Functions can return a `Request<T>` union (e.g., `NeedUser(id)`). The host app fulfills it and calls the function again (Resume).

## 4. OpenTelemetry (OTEL) Integration

Observability is "Always On."

- **Mechanism**: The Source Generator injects `Activity.Start()` / `Activity.Stop()` into every generated pure function.
