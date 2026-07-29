# Harness-altitude audit

**The failure mode** (#615, proven twice by #608): a unit harness that
constructs its own inputs cannot see bugs that live in the gap between what it
constructs and what the pipeline actually produces. `ModuleVcGeneratorTests`
called only `TrulicParser.Parse` — no semantic analysis, no binder scope from a
real declaration — so every fixture was a hand-typed AST with the subject
conveniently at function-parameter level. Two soundness defects (a false
`Verified` and a spurious `Failed`) were invisible to it and surfaced the
moment a pipeline-level fixture (`MatchExhaustivenessPipelineTests`) existed.

**Why altitude matters here specifically** (corrected in review — the original
draft claimed an analyzed-AST shape gap that does not exist): production runs
`SemanticAnalyzer.Analyze` and **aborts on analysis errors before any
verification phase runs** (the post-analysis error gate at the top of
`VerifyRunner`'s pipeline). `AnalysisResult.Modules` returns the *original*
module ASTs — the UFCS-rewritten set is internal to `SemanticAnalyzer.Analyze`
and never escapes it — and `ModuleVcGenerator` performs its own
`UfcsRewriter.RewriteModule` at the start of its run, so parse-only
fixtures do *not* differ from production in AST shape. What they skip is the
**gate**: a parse-only fixture can be a program analysis would refuse, which
the shipped pipeline would never verify — so a component's behaviour on it is
untestable-in-production territory, and an assertion about it pins nothing a
user can reach. And they skip everything downstream of VC generation (emit,
Roslyn, execution), which is where #608's two soundness defects became
visible.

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
| `DecisionTableGeneratorTests` | 3 | no | high | `ResolveColumn` classification is asserted on fixtures never gated as analysis-clean — a refused program's columns are ones production never classifies |
| `RefinedAliasConstraintTests` | 11 | no | high | Alias-chain fixtures are easy to write in shapes analysis would refuse (broken chains, conflicting checks), and none of the eleven is gated |
| `RejectionProducibilityTests` / `RejectionWitnessIndexTests` | 4 / 5 | no | high | Rejection contracts are easy to declare in analysis-refused shapes; the effective sets (injected `InvalidState`, extern faults) come from the generator's own helper, so the exposure is the gate, not a different AST |
| `ModuleVcEnumerationConsistencyTests` | 6 | no | medium | Enumeration-count invariants asserted on ungated fixtures; a count proven on a program analysis refuses pins nothing reachable |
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

1. **New verification tests assert their fixture is analysis-clean** before
   feeding it to the component: parse, run `SemanticAnalyzer.Analyze`, assert
   zero errors, then feed the modules. The AST is the same either way (see
   above); the assertion is what buys altitude — it proves the fixture is a
   program the production gate would actually let through to verification. A
   shared fixture helper keeps this one line.
2. **Migrate the `high` rows opportunistically** — whenever a PR touches a
   component, move its fixtures to analyzed modules in the same PR. A
   wholesale rewrite is not required; the table is the worklist.
3. **Every claim family keeps one pipeline-level fixture** in the
   `MatchExhaustivenessPipelineTests` style (source on disk through
   `IncrementalDriver`/`VerifyRunner`), because analyzed-module unit fixtures
   still skip codegen and execution.
