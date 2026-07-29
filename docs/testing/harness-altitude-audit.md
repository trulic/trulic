# Harness-altitude audit

**The failure mode** (#615, proven twice by #608): a unit harness that
constructs its own inputs cannot see bugs that live in the gap between what it
constructs and what the pipeline actually produces. `ModuleVcGeneratorTests`
called only `TrulicParser.Parse` — no semantic analysis, no binder scope from a
real declaration — so every fixture was a hand-typed AST with the subject
conveniently at function-parameter level. Two soundness defects (a false
`Verified` and a spurious `Failed`) were invisible to it and surfaced the
moment a pipeline-level fixture (`MatchExhaustivenessPipelineTests`) existed.

**Why altitude matters here specifically:** the production verify path does
not run on parsed modules. `VerifyRunner` replaces them with the **analyzed**
set — `parsedModules = analysis.Modules` (`VerifyRunner.cs:160`) — which has
been through `SemanticAnalyzer`, including the `UfcsRewriter` qualification
rewrites. A test that parses source and hands it straight to a verification
component is exercising an input shape the shipped pipeline never produces.

## Audit: Trulic.Verification.Tests classes that parse source

Method: grep census of `TrulicParser.Parse` vs `SemanticAnalyzer`/`Analyze(`
per class (2026-07, this PR's branch). Counts are approximate (textual), and
"parse-only" is not automatically a defect — a class unit-testing a pure
component on hand-built inputs is fine *if* nothing it asserts depends on
analyzed-module shape. The **Risk** column is that judgement call; `high`
means the class asserts on VC/discharge outcomes that production computes from
analyzed modules.

| Class | Parses | Analyzes | Risk | Note |
|---|---|---|---|---|
| `ModuleVcGeneratorTests` | 8 | no | high | The proven case (#608); pipeline complement exists (`MatchExhaustivenessPipelineTests`) but the unit corpus still feeds raw ASTs |
| `DecisionTableGeneratorTests` | 3 | no | high | `ResolveColumn` classifies from declared types; raw vs rewritten subjects can classify differently |
| `RefinedAliasConstraintTests` | 11 | no | high | Alias chains are exactly what analysis resolves |
| `RejectionProducibilityTests` / `RejectionWitnessIndexTests` | 4 / 5 | no | high | Rejection sets change under analysis (injected `InvalidState`, extern faults) |
| `ModuleVcEnumerationConsistencyTests` | 6 | no | medium | Enumeration counts could differ post-rewrite |
| `EntityIdentityProjectionTests` | 6 | no | medium | Identity projection over raw entity decls |
| `FunctionCheckAssumptionTests` | 4 | no | medium | Check clauses are code roots the analyzer touches |
| `CrossModuleAliasDischargeTests` / `ExternTaintDischargeTests` | 1 / 1 | no | medium | Cross-module resolution is analysis work |
| `ProjectionDomainAxiomTests` / `RecursiveEnvelopeDetectorTests` / `SmtDefectFreedomTests` / `ProofDischargeEngineTests` / `ProofStatusTests` / `DocClaimStatusMapTests` | 1–3 | no | low | Mostly pure-component contracts over the parsed shape |
| `SmtEncoderTests` / `ConjectureSamplerTests` / `Z3ContextGateConcurrencyTests` / `TableSiteCoverageConvergenceTests` / `ModuleAnalysisTests` | 1–59 | no | low | Unit-test the component itself (`ModuleAnalysis` *is* the resolution layer; the encoder takes built VCs) |
| `ProofRefusalPredicateTests` | 3 | partial | low | The one class already reaching for analysis |
| `MatchExhaustivenessPipelineTests` | 1 | full pipeline | — | The altitude-correct pattern: parse → analyze → emit → Roslyn → execute from source on disk |

Not audited class-by-class: `Trulic.Compiler.Tests` (its analyzers are the
stage under test, so parse-only is usually the right altitude there) and
`Trulic.Lsp.Tests` (runs against the in-memory workspace, which analyzes).
Extend this table if a defect ever lands in their gap.

## Remediation guidance

1. **New verification tests default to analyzed modules**: parse, run
   `SemanticAnalyzer.Analyze`, assert no errors, and feed `analysis.Modules` —
   not the raw parse — to the component under test. A shared fixture helper
   keeps this one line.
2. **Migrate the `high` rows opportunistically** — whenever a PR touches a
   component, move its fixtures to analyzed modules in the same PR. A
   wholesale rewrite is not required; the table is the worklist.
3. **Every claim family keeps one pipeline-level fixture** in the
   `MatchExhaustivenessPipelineTests` style (source on disk through
   `IncrementalDriver`/`VerifyRunner`), because analyzed-module unit fixtures
   still skip codegen and execution.
