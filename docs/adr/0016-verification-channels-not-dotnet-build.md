---
status: accepted
date: 2026-07-15
---

# Verification runs in the LSP and in CI — never inside `dotnet build` by default

ADR-0002 deferred the question of an MSBuild verification target (#294). This
ADR answers it.

## Decision

Verification has two canonical channels, and `dotnet build` is deliberately
not one of them:

1. **Edit-time — the LSP.** Live verification (ADR-0004) is the fast feedback
   loop where failures should be caught.
2. **Gate-time — CI.** `trulic compile verify` is the enforcement point. The
   `trulic init` scaffold wires this gate by default, so every project born
   from the tooling enforces verification from day one. The design
   philosophy's "the build pipeline fails" means exactly this: *the pipeline*,
   not the C# compiler.
3. **`dotnet build` never runs verification by default — permanently.** In
   the .NET ecosystem, `build` compiles and analyzes; it does not run tests.
   Trulic verifications are the test-equivalent artifact. Putting Z3 in the
   inner build loop breaks the ecosystem's contract about what `build` costs
   (30–50 MB of native solver per RID, hot-rebuild inflation in IDEs, an SDK
   floor rise from netstandard2.0 to net10 for merely building), and it
   duplicates a gate CI already holds with better incrementality (proof cache
   + `proof-status.json` are designed for CI diffing).

An **opt-in** MSBuild target (`Trulic.Verification.Build`,
`<TrulicVerifyOnBuild>true</TrulicVerifyOnBuild>`) remains future work, gated
on demonstrated adopter demand — plausible constituency: regulated shops
wanting a local-machine gate. It ships as an explicit opt-in package and is
never enabled by install. Until someone asks, it does not exist.

## Consequences

- #294 closes with this ADR; a fresh issue tracks the opt-in target if and
  when demand materializes.
- The getting-started guide and `init` scaffold present CI + LSP as the
  complete enforcement story.
