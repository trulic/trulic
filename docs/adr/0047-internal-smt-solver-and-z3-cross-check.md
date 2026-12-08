---
status: accepted
date: 2026-12-08
---

# Pure-C# internal SMT solver with Z3 fallback and cross-check

## Context

`Trulic.Verification` discharges `verify … forall` claims, landing-gate checks, dead-outcome checks, row suggestions, whole-module VCs, and mutation equivalence checks through SMT queries ([ADR-0002](0002-unified-verification-runtime.md)). Previously, the parent process built native `Microsoft.Z3.Context` ASTs, serialized each query to SMT-LIB2, and dispatched every check to a Z3 child-process worker so an external watchdog could kill stalled native solves (#716).

Most Trulic queries sit inside small, decidable ground fragments: propositional logic, linear integer and real arithmetic, mixed `Int`/`Real` comparisons, `if`-`then`-`else` expressions, exact `Decimal` range/witness checks, and ground uninterpreted functions for record projections and union accessors. Paying native AST construction and child-process IPC for every such query added overhead across `trulic compile`, live LSP verification, and mutation runs.

Removing Z3 completely is not viable: Trulic still needs Z3 for non-linear arithmetic, integer division/modulo/floor, sequence operations, quantifiers, tracked unsat cores (`verify.collectProofEvidence`), optimization bounds, and opt-in proof artifacts ([ADR-0035](0035-opt-in-z3-proof-artifacts.md)).

## Decision

The verification runtime keeps Z3 bundled as the general solver and reference oracle, and places a managed SMT IR and pure-C# internal solver in front of the Z3 worker pool (#1635, #1636, #1638).

- **Managed SMT IR and reused Z3 worker contexts (#1635).** `Trulic.Verification.Smt.Ir` (`SmtIr`, `BigRational`, `SmtLib2Emitter`) replaces native `Microsoft.Z3.Context` construction in the parent process. Every managed `Expr` carries incrementally maintained `TermFeatures` bitflags. When a query goes to Z3, `SmtLib2Emitter` emits canonical SMT-LIB2 text and sends it to a reusable Z3 worker process whose native `Microsoft.Z3.Context` is recycled across queries (`ManagedSmtIrAndWorkerTests`).
- **Pure-C# internal solver fast path (#1636).** `BoundedSolver.Check` attempts `InternalSmtSolver.TrySolve` (`src/Trulic.Verification/Smt/Solver/InternalSmtSolver.cs`, `LinearSimplex.cs`) in-process before invoking a Z3 worker:
  - **O(1) entry gate.** Queries skip the internal solver immediately when `TRULIC_SMT_SOLVER=z3`, when tracked assertions (`UnsatCore`) or `SolverExperiment` hooks are active, or when the top-level assertions carry any unsupported `TermFeatures` flag (`HasNonLinear`, `HasDivModFloor`, `HasSeq`, `HasIsInt`, `HasQuantifier`). `BoundedOptimize` and `NativeBoundedSolver` always run on Z3.
  - **Supported fragments.** Ground `QF_BOOL`, `QF_LIA`, `QF_LRA`, mixed `Int`/`Real` (`Int2Real`), `ITE` expressions, Trulic's `HeldExactly` exact-`Decimal` predicate (positive top-level constraints and range-violation witnesses), ground uninterpreted functions via Ackermannization (up to 6 distinct argument tuples per function declaration), and uninterpreted-sort equalities and `distinct` constraints.
  - **Staged search.** Queries pass through Tier-0 unit substitution and conjunct pruning, a Tier-0.5 pure-linear conjunction fast path (bypassing CNF and DPLL(T)), and a DPLL(T) engine paired with `LinearSimplex` (incremental exact Dual Simplex over `BigRational` with infinitesimal `DeltaRational` strict bounds, a zero-tableau pure-interval fast path for single-variable constraints, and bounded Branch-and-Bound for `Int` variables).
  - **Bounded, sound fallback.** Hitting an internal budget (4096 clauses, 512 decisions, 256 conflicts, 512 simplex pivots, 64 branch-and-bound nodes, or 6 Ackermann tuples per UF), an unsupported expression shape, or an UNSAT result under an under-approximated non-top-level `HeldExactly` returns `null`, causing `BoundedSolver` to fall back to Z3 transparently.
- **Soundness checks and verification against Z3 (#1636, #1638).**
  - **SAT model self-validation.** Before returning `SATISFIABLE`, `InternalSmtSolver` evaluates every original top-level assertion and every positive `HeldExactly` exact-`Decimal` requirement directly against the candidate model. Any mismatch discards the candidate and falls back to Z3.
  - **Solver mode override (`TRULIC_SMT_SOLVER`).** `SolverBounds` reads `TRULIC_SMT_SOLVER`:
    - `auto` / `default` / `internal` (or unset): internal solver first with Z3 fallback.
    - `z3`: bypass the internal solver and send every query to Z3 workers.
    - `cross-check` / `crosscheck`: whenever the internal solver returns `SATISFIABLE` or `UNSATISFIABLE`, run the same assertion set through Z3 and compare statuses (`BoundedSolver.CompareCrossCheckStatus`). Any `SATISFIABLE`/`UNSATISFIABLE` disagreement throws immediately with the emitted SMT-LIB2 query; Z3 `UNKNOWN` is logged to `stderr` as inconclusive.
  - **Continuous Z3 cross-checking.** `InternalSmtSolverTests` exercises the supported fragments and a focused `.trulic` corpus in `cross-check` mode on every pull request and local test run. In CI (`.github/workflows/dotnet-tests.yml`), both `Verification Tests` and `Trulic dogfood gate` run with `TRULIC_SMT_SOLVER=cross-check` on every non-`pull_request` run (`push` to `main` and manual dispatches), checking every internal-solver verdict across the full verification suite and root Trulic system against Z3.
- **Unchanged verification contracts.** The runtime claim cross-check (`TRULIC3024`, [language reference §6.9.7](../language-reference.md#697-the-run-checks-z3s-answer)), opt-in Z3 proof artifacts (`trulic compile --report proofs=<DIR>`, [ADR-0035](0035-opt-in-z3-proof-artifacts.md)), and the proof cache key (`TrulicVersion.ProofCacheKey`, [ADR-0002](0002-unified-verification-runtime.md#cache--logichash-toolchainversion-shared-with-207-amended-2026-09-20)) remain unchanged. Because `Trulic.Verification`'s assembly MVID enters `ProofCacheKey`, any edit to the internal solver invalidates cached proofs automatically. `InternalSolverBenchmarks` (`src/Trulic.Benchmarks/InternalSolverBenchmarks.cs`, covered by `--smoke`) tracks cold-query latency against Z3 workers.

## Consequences

- Eligible linear, boolean, and ground UF queries discharge in-process in pure C# without native interop or child-process IPC, while unsupported or hard queries fall back to Z3 without changing Trulic's four-state verification model or refusal boundary.
- A soundness defect in the internal solver is caught by three independent layers: SAT model self-validation at solve time, Z3 differential cross-checking in `InternalSmtSolverTests` and `main` CI runs, and runtime execution cross-checking (`TRULIC3024`) on `verify … forall` claims.
- `Microsoft.Z3` remains bundled unconditionally ([ADR-0002](0002-unified-verification-runtime.md), [ADR-0031](0031-solver-package-from-the-upstream-release.md)); the internal solver is a verified fast path, not a Z3 replacement.

## Supersedes and related documents

- Amends [ADR-0002](0002-unified-verification-runtime.md) (parent-process native Z3 AST construction and Z3-only dispatch for ground linear/boolean/UF queries).
- Preserves [ADR-0031](0031-solver-package-from-the-upstream-release.md) (upstream Z3 packaging) and [ADR-0035](0035-opt-in-z3-proof-artifacts.md) (opt-in Z3 proof-log artifacts).
- Updates `CONTEXT.md`, [docs/architecture.md](../architecture.md), [docs/language-reference.md](../language-reference.md), [docs/agents/compiler.md](../agents/compiler.md), [CONTRIBUTING.md](../../CONTRIBUTING.md), and [README.md](../../README.md).

## Rejected alternatives

- **Replacing Z3 completely.** Rejected. Non-linear arithmetic, sequences, div/mod/floor, quantifiers, unsat cores, optimization, and proof logs all require Z3's full theory stack.
- **Trusting internal SAT models without self-validation.** Rejected. Re-evaluating the original managed assertions over the returned model is cheap and prevents encoding or simplex bugs from surfacing false counterexamples or false witnesses.
- **Running `TRULIC_SMT_SOLVER=cross-check` on every PR unconditionally.** Rejected for PR latency, since running Z3 beside every internal query surrenders the internal solver's speedup on full-suite PR runs; PRs still run focused differential Z3 checks in `InternalSmtSolverTests`, and `main` pushes cross-check the full verification suite and dogfood gate.
- **Keeping native `Microsoft.Z3.Context` in the parent process.** Rejected. Native AST nodes carried interop overhead and native allocator pressure in the parent even for queries that either discharge internally or serialize to a child worker.
