# Performance Baselines

Committed reference numbers for comparing future Trulic changes against the current toolchain.

## Machine and runtime

- **Hardware:** Apple M5 Pro, 18 physical cores, 64 GB RAM
- **OS:** macOS 26.6 (Arm64)
- **Runtime:** .NET 11.0.1 (SDK 11.0.101, Arm64 RyuJIT AdvSIMD)
- **Machine-readable snapshot:** [`baseline.json`](baseline.json) (49 benchmarks across frontend, analysis, codegen, source generator, docs, decisions, focused check, exploration, LSP, and editor scenarios)

## Commands

Run from the repository root in `Release` configuration:

```bash
# Verify every benchmark class runs one iteration (CI gate: 52 classes, 255 methods)
dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- --smoke

# Compare current performance against the committed baseline (exits 1 if slower than threshold)
dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- \
  --baseline --compare docs/benchmarks/baseline.json --threshold 15

# Refresh the committed baseline snapshot
dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- \
  --baseline --write docs/benchmarks/baseline.json

# Profile every compile stage on examples/ (19 files, cold and warm proof cache)
dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- --compile-stages

# Measure focused check latency and time-to-first-failure
dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- --focused-check

# Measure LSP workspace init, edits, requests, and live verification on this 8-project repo
dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- --editor-report

# Run steady-state BenchmarkDotNet suites (ShortRun, Tier-1 PGO)
dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- \
  --job short --memory --filter '*SemanticScalingBenchmarks.*'
```

> **Timing note:** In-process `--baseline` runs capture deterministic per-operation allocations and quick timing checks, while BenchmarkDotNet (`--job short --memory`) measures steady-state Tier-1 Dynamic PGO timing after full warmup. Confirm any borderline `--baseline` timing delta with BenchmarkDotNet before treating it as a regression.

## Steady-state BenchmarkDotNet baselines (`ShortRun`)

### Frontend, analysis, codegen, and source generator

| Area | Benchmark | Mean | Allocated |
| --- | --- | ---: | ---: |
| Lexer | `Tokenize_Shared` | 7.62 µs | 34.7 KB |
| Lexer | `Tokenize_Large` | 35.56 µs | 152.5 KB |
| Parser | `Parse_Shared` | 39.36 µs | 105.3 KB |
| Parser | `Parse_V03Features` | 21.33 µs | 73.4 KB |
| Parser | `Parse_MixedLarge` | 142.08 µs | 477.5 KB |
| Formatter | `Format: Shared.trulic` | 208.64 µs | 653.2 KB |
| Formatter | `Format: Orders.trulic` | 257.20 µs | 824.3 KB |
| Formatter | `Format: examples/ corpus (20 files)` | 5.36 ms | 14.05 MB |
| Analysis | `Analyze_Medium` | 1.67 ms | 3.52 MB |
| Analysis | `Analyze_Large` | 5.26 ms | 10.54 MB |
| Analysis | `Analyze_FiveModules` | 2.20 ms | 3.85 MB |
| Scaling | `Semantic analysis: 10 independent modules` | 2.66 ms | 6.01 MB |
| Scaling | `Semantic analysis: 50 independent modules` | 7.00 ms | 31.30 MB |
| Scaling | `Semantic analysis: 200 independent modules` | 21.88 ms | 149.43 MB |
| Taint | `TaintAnalysis: 10 tags, 30 funcs` | 2.88 µs | 14.8 KB |
| CodeGen | `Emit_Shared` | 203.65 µs | 1.15 MB |
| CodeGen | `Emit_V03Features` | 500.90 µs | 2.12 MB |
| CodeGen | `Emit_Large` | 2.36 ms | 15.96 MB |
| Pipeline | `Parse/analyze/direct emit: Shared` | 2.77 ms | 5.11 MB |
| Pipeline | `Parse/analyze/direct emit: 10 modules` | 19.27 ms | 39.10 MB |
| Pipeline | `Parse/analyze/direct emit: 50 modules` | 113.31 ms | 199.83 MB |
| SourceGen | `Generator cold: 10 files` | 7.40 ms | 40.36 MB |
| SourceGen | `Generator cold: 50 files` | 80.73 ms | 204.70 MB |
| SourceGen | `Generator warm: unchanged 50 files` | 2.47 ms | 212.9 KB |
| SourceGen | `Generator incremental: identical replacement (1/50)` | 0.85 ms | 230.5 KB |
| SourceGen | `Generator incremental: body edit (1/50)` | 3.59 ms | 4.49 MB |
| SourceGen | `Generator incremental: add function (1/50)` | 4.97 ms | 5.72 MB |

### Documentation, decisions, exploration, and LSP

| Area | Benchmark | Mean | Allocated |
| --- | --- | ---: | ---: |
| Docs | `DocModel: examples/ (20 modules)` | 9.90 ms | 14.90 MB |
| Docs | `Markdown: examples/ per-module render` | 1.88 ms | 4.35 MB |
| Docs | `HTML guide: examples/ (offline index.html)` | 3.63 ms | 11.10 MB |
| Docs | `JSON Doc: 5 modules` | 118.52 µs | 193.8 KB |
| Docs | `OpenAPI parse-error schema: examples/` | 2.43 µs | 9.8 KB |
| Docs | `Glossary Markdown: examples/` | 130.92 µs | 301.9 KB |
| Docs | `Events + Flows Markdown: examples/` | 41.04 µs | 101.3 KB |
| Docs | `Decision log Markdown: 20 decisions` | 36.96 µs | 80.2 KB |
| Decisions | `DecisionIndex.Bind: 20 decisions (5 modules)` | 2.62 ms | 4.45 MB |
| Decisions | `DecisionReviews.Compare: cold` | 780.14 µs | 949.4 KB |
| Decisions | `DecisionReviews.Compare: warm match (40 targets)` | 813.66 µs | 1.16 MB |
| Exploration | `ProjectExploration: Orders.trulic (budget 200)` | 3.86 ms | 5.87 MB |
| Exploration | `ProjectExploration: examples/ (20 mods, budget 1000)` | 85.34 ms | 103.38 MB |
| Exploration | `CompareEngines` | 4.13 ms | 1.04 MB |
| LSP | `Completion at imported call (200 modules)` | 447.70 µs | 743.1 KB |
| LSP | `Signature help at imported call (200 modules)` | 370.86 µs | 635.9 KB |
| LSP | `References warm (200 modules)` | 8.22 µs | 39.7 KB |
| LSP | `SymbolGraph cold: edit core module (200 modules)` | 36.34 ms | 107.87 MB |
| LSP | `Rename warm: widely-used type (200 modules)` | 53.82 ms | 119.04 MB |
| LSP | `Move warm: dependency + import plan (200 modules)` | 50.97 ms | 117.21 MB |
| LSP | `ExtractType` | 593.77 µs | 639.4 KB |
| LSP | `ExtractFunction` | 1.29 ms | 741.1 KB |
| LSP | `DecisionEdits.Extract` | 1.07 ms | 596.4 KB |

## Real-project compile stages (`--compile-stages`, `examples/`, 19 files)

| Stage | Warm Elapsed (ms) | Warm Alloc (MB) | Detail |
| --- | ---: | ---: | --- |
| 1. Read files from disk | 0.46 | 0.41 | 19 files |
| 2. Parse all modules | 24.85 | 2.32 | 19 modules |
| 3. Formatter check | 39.04 | 16.18 | 19 formatted |
| 4. SemanticAnalyzer.AnalyzeProject | 49.29 | 56.41 | 0 diagnostics |
| 5. CodeGenPipeline.EmitProject | 27.27 | 45.70 | 120 `.g.cs` files |
| 6. Roslyn compile + load + execute rows | 439.97 | 181.07 | 207 verify rows |
| 7. DeadOutcomeRule.Run (SMT) | 27.92 | 33.15 | 0 findings |
| 8. LogicHasher.ComputeTargetHashes | 12.24 | 19.14 | 125 targets |
| 9. ProofConjectureDispatcher.Run | 35.62 | 17.94 | 12 forall claims |
| 10. TrulicCoverage.Compute | 5.73 | 2.83 | 85 owners |
| 11. OutcomeObligationRule.Check | 41.85 | 18.38 | 0 findings |
| 12. ModuleVcGenerator.Run | 68.23 | 30.28 | 52 VCs |
| 13. ProjectExploration.Run (budget 1000) | 267.13 | 133.51 | 65 checks |
| 14. DocSystemBuilder.Build | 31.05 | 15.81 | 19 doc modules |
| 15. Docs Markdown emit | 4.15 | 3.22 | 20 pages |
| 16. Docs HTML emit (`index.html`) | 5.05 | 9.84 | 337 KB |
| 17. Docs JSON + OpenAPI emit | 3.38 | 1.70 | 816 KB |
| **TOTAL (warm)** | **1,083.23** | **587.88** | |

## Focused check, real-repo editor, and CLI wall-clock

### Focused check (`--focused-check`)

| Scenario | Median (ms) | First Failure (ms) | Detail |
| --- | ---: | ---: | --- |
| Small (1 mod): cold check | 5.7 | — | 4 fresh |
| Small (1 mod): warm unchanged | 0.3 | — | 4 reused |
| Multi (20 mods): warm unchanged | 3.4 | — | 207 reused |
| Multi (20 mods): named rule warm | 3.2 | — | 4 reused |
| Multi (20 mods): threshold edit (fail) | 10.7 | 9.0 | 4 fresh, 1 failed |

### Real-repo LSP (`--editor-report`, 8 owned projects, 54 `.trulic` documents)

| Scenario | Median (ms) | P95 (ms) | Alloc |
| --- | ---: | ---: | ---: |
| `OpenFolder` (8-project workspace) | 250.81 | 336.38 | 66.7 MB |
| Signature edit (`ProgressPolicy`) | 113.46 | 193.94 | 86.6 MB |
| Transitions edit (`examples/Orders`) | 27.04 | 49.74 | 17.4 MB |
| Flat 16-mod: body edit (incremental hit) | 1.45 | 7.12 | 1.14 MB |
| Hover (warm) | 0.01–0.02 | 0.02 | 12–22 KB |
| Hover after edit (cold SymbolGraph) | 0.19 | 0.22 | 290 KB |
| FormatDocument (`Orders.trulic`) | 0.64 | 5.16 | 523 KB |
| Live verification: pure leaf body edit → settled | 2.05 | 2.16 | — |
| Live verification: `Orders` body edit → instant rows | 9.28 | 12.17 | — |
| Live verification: `Shared` cross-file → settled | 46.84 | 67.81 | — |
| `ExplorationStatus.AfterEdit` (budget 8) | 0.02 | 0.03 | 18.8 KB |

### End-to-end CLI wall-clock (copy of `examples/` and `extern` host module)

| Command | Median Wall-Clock |
| --- | ---: |
| `trulic --version` | 62.6 ms |
| `trulic check --no-session` (warm, 20 modules) | 127.0 ms |
| `trulic check` (warm session, 20 modules) | 38.8 ms |
| `trulic check --no-session` (after 1-file rule edit) | 540.7 ms |
| `trulic check` (warm session, after 1-file rule edit) | 45.5 ms |
| `trulic check` (warm session, after 1-example edit `--explain`) | 49.7 ms |
| `trulic check --no-session` (`extern` `.impl.cs` edit, Roslyn fallback) | 1,039.0 ms |
| `trulic check` (warm session, `extern` `.impl.cs` edit, Roslyn fallback) | 58.8 ms |
| `trulic compile --no-explore` (warm) | 2.29 s |
| `trulic compile` (warm, with 1,000-input exploration) | 2.76 s |
