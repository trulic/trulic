---
status: accepted
date: 2026-07-15
amended: 2026-08-13
---

# Verification runs in the LSP and in CI — never inside `dotnet build` by default

ADR-0002 deferred the question of an MSBuild verification target (#294). This
ADR answers it.

> **Amendment 2026-08-13 ([ADR-0025](0025-test-surface-on-microsoft-testing-platform.md)).**
> A third surface now runs `verify` rows: a Microsoft.Testing.Platform test
> framework that shows each row in Test Explorer, `dotnet test`, and Rider. It
> adds nothing to `dotnet build`, so the decision below is unchanged. It also
> carries no solver — [ADR-0023](0023-verification-execution-package-split.md)
> splits the solver-free execution core out, so the third surface does not
> relocate the cost this ADR refuses. The surface runs the `verify` tier only;
> `trulic compile` stays the enforcement point, and
> [ADR-0024](0024-manifest-lists-undischarged-claims.md) makes the proof and
> conjecture boundary visible in the tooling rather than only in prose.

## Decision

Verification has two canonical channels, and `dotnet build` is deliberately
not one of them:

1. **Edit-time — the LSP.** Live verification (ADR-0004) is the fast feedback
   loop where failures should be caught.
2. **Gate-time — CI.** `trulic compile` is the enforcement point. The
   `trulic init` scaffold writes the `trulic.json` and tool manifest the gate
   runs from; since #922 it writes no CI workflow, because `trulic compile` is
   the gate wherever a project runs it. The design
   philosophy's "the build pipeline fails" means exactly this: *the pipeline*,
   not the C# compiler.
3. **`dotnet build` never runs verification by default — permanently.** In
   the .NET ecosystem, `build` compiles and analyzes; it does not run tests.
   Trulic verifications are the test-equivalent artifact. Putting Z3 in the
   inner build loop breaks the ecosystem's contract about what `build` costs
   (tens of MiB of native solver per RID at Microsoft.Z3 5.1.0, over six
   identifiers, the sizes `Z3PackageAcquisitionTests` asserts; hot-rebuild
   inflation in IDEs; an SDK floor rise from netstandard2.0 to net10 for merely
   building), and it duplicates a gate CI already holds with better
   incrementality (the proof cache the language server shares keeps the
   build's verification incremental).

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
