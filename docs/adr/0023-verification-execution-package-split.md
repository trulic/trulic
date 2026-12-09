---
status: accepted
date: 2026-08-13
amended: 2026-10-21
---

# The `verify` execution core splits out of `Trulic.Verification`

`Trulic.Verification` holds two things that ADR-0002 already calls different
tiers: the executor that runs `verify` assertions, and the SMT machinery that
discharges `proof` / `conjecture` / module VCs. The assembly carries
`Microsoft.Z3` and `Microsoft.CodeAnalysis`, so anything that references it
pays for the solver.

Measured on an adopter test project that referenced the assembly, at
Microsoft.Z3 4.11.2: 68 MB of native solver across three RIDs, and 111 MB of
total output. [ADR-0031](0031-solver-package-from-the-upstream-release.md) moved
the pin to 5.1.0, whose payload is larger and spread across six RIDs — the
payload `Z3PackageAcquisitionTests` asserts — so the number this decision rested
on has grown. The `verify` execution path calls no solver
code. It imports only `System`, `Trulic.Runtime.Internal.Verification`, and
`Trulic.Verification.Internal`.

## Decision

A new **`Trulic.Verification.Execution`** project holds the solver-free
`verify` execution core. `Trulic.Verification` references it and keeps the SMT
half, so the CLI and the LSP are unchanged.

Moved down: `ManifestLoader`, `VerificationExecutor`,
`Internal.CapturingRunContext`, `VerificationResult`, `ModuleVerification`,
`ExecutionTrace`, `CapabilityDefaults`, `VerificationPolicy.trulic`, and the
state-mapping half of `VerificationStatePolicy`.

Kept above: `Smt/`, `Mutation/`, `Purity/`, `Export/`, `Coverage/`,
`VerificationPipeline`, `TraceCoverageChecker`, and the severity-mapping half
of `VerificationStatePolicy`.

Two supporting moves make the split real:

1. **`CanonicalCapabilityDefaults` moves to `Trulic.Runtime`.** It lived in
   `Trulic.Compiler`, which references `Microsoft.CodeAnalysis.CSharp`. Without
   this move the split still drags Roslyn. `Trulic.Runtime` is netstandard2.0
   and Roslyn-free, and it already holds `VerifyEntry`.
2. **`VerificationStatePolicy` splits at the Roslyn line.** Its severity
   mapping targets `Trulic.Compiler.Diagnostics.DiagnosticSeverity`, so that
   half cannot move.

Every moved type keeps the `Trulic.Verification` namespace. The new project
sets `RootNamespace` deliberately. The split is therefore a packaging change,
not an API break.

`Trulic.Verification.Execution` ships as a NuGet package.
`Trulic.Verification` does not, and its unused `PackageId` is replaced with an
explicit `IsPackable=false`.

## Considered options

- **Push the execution core into `Trulic.Runtime`.** Rejected. ADR-0002
  separates the ABI adopters deploy from the tooling that runs at build and
  edit time. This would put an executor in every production deployment.
- **Keep one assembly and re-implement execution in the consumer.** Rejected.
  It forks the executor and breaks the single-runtime guarantee of ADR-0002.

## Consequences

- A CI gate builds a probe project that references only the downstream package.
  The gate fails if any `Microsoft.Z3`, `libz3`, or `Microsoft.CodeAnalysis`
  file lands in the probe's output directory. It also holds a stated output
  size budget. Reviewing for this property is not enough — one `using`
  restores the dependency.
- `VerificationPolicy.trulic` leaves `src/Trulic.Verification/`, which was a
  path-keyed input to `compile format --check`, `compile verify`,
  `compile mutate --fail-on-new`, and the `docs-drift` regen map. All four
  gained the new project. Since #922 (2026-10-21) the root `trulic.json` makes
  the repository one system, so `trulic compile fix --check` and
  `trulic compile` read every project without a path list.
- `mutation-baseline.json` split into one file per project. Module identity is
  the declared dotted name (ADR-0014, default mode `declared`), so the baseline
  keys did not change. Only their file home moved. #922 merged the files back
  into one `mutation-baseline.json` at the root.
