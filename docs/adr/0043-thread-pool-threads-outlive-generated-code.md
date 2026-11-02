---
status: accepted
date: 2026-10-30
---

# Thread-pool threads outlive generated code

This ADR supersedes the #524 statement in ADR-0031.

## Context

The Verification test host died with exit 139 in about 1 of 21 runs, with no
failed test (#524). ADR-0031 and the code named a race in the Z3 native
initialization. `Z3ContextGate` locked context construction, and the suite ran
its collections in series. The crash continued.

A heap dump of one crash showed a different cause:

- The fault is in the .NET background GC sweep, on an object whose method table
  is zero. No thread has a Z3 or Trulic frame.
- Pool threads still hold collectible thread-static data after every
  collectible type that owns such data has unloaded.
- A libz3 built with AddressSanitizer finds no error in Z3.

This is the .NET runtime defect
[dotnet/runtime#134928](https://github.com/dotnet/runtime/issues/134928). A
thread touches a thread-static field of a type in a collectible load context.
The context unloads, and the runtime gives the thread-static index to a new
type. When the old thread exits, the runtime frees a handle against the wrong
loader allocator, and the GC heap is corrupt. `.ToList()` over a generated
record is enough to touch such a field, through `ArrayPool<T>.Shared`.
[dotnet/runtime#134983](https://github.com/dotnet/runtime/pull/134983) fixes
it in main. The .NET 10 backport is not released.

Trulic runs generated code in collectible load contexts: verify rows, the
execution stage and mutation, on pool threads. The test hosts, `trulic
compile` and the LSP all do this. Z3's own `Context` constructor already locks
construction, so `Z3ContextGate` added nothing.

## Decision

1. **Pool threads never retire.** `src/Directory.Build.props` sets
   `System.Threading.ThreadPool.ThreadTimeoutMs` to `-1` for every host.
   A thread that ran generated code then lives until the process ends, so it
   never exits after an unload. `ThreadPoolKeepAliveTests` and
   `ThreadPoolKeepAliveHostTests` assert the setting.
2. **`Z3ContextGate` is removed.** Each site calls `new Context(..)`.
3. **The Verification suite runs its collections in parallel again.**

## Consequences

- Idle pool threads keep their stacks. The pool grows to its peak and stays
  there.
- A thread that Trulic code makes and ends itself is not covered. Run generated
  code on pool threads only.
- Remove the setting when the supported runtime carries the fix.

## Evidence

These checks ran once, by hand, on .NET 10.0.14. CI does not re-take them.

| Check | Result |
|---|---|
| A library with one record and one LINQ call, loaded in a collectible context. A worker thread runs it, the context unloads, then the worker exits | Exit 139 in 3 of 3 runs |
| The same, and the worker exits before the unload, or never exits | Clean in 6 of 6 runs |
| `Parallel.For` over that code, unload, idle; `ThreadTimeoutMs` 200 | Exit 139 in 3 of 3 runs |
| The same; `ThreadTimeoutMs` -1 | Clean in 3 of 3 runs |
