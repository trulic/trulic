---
status: accepted
date: 2026-10-30
---

# ADR-0043. Keep pool threads alive across generated code unloads

A verification host sometimes crashed after all tests had finished.
A reproduction required only a generated record, a collection operation and a worker that exited after the load context unloaded.
Serial access to the solver could not prevent that sequence.

The [runtime defect](https://github.com/dotnet/runtime/issues/134928) concerned thread-local storage for collectible types.
After unload, the runtime could reuse an index before a worker released the old handle.
The resulting corruption surfaced later during garbage collection.

Keep pool threads alive for the lifetime of the tool process.
This trades idle stack space at peak thread count for a predictable lifetime.
It does not protect a short-lived thread created outside the pool.
Revisit the workaround against the [runtime fix](https://github.com/dotnet/runtime/pull/134983) and the original unload sequence when the supported runtime changes.
