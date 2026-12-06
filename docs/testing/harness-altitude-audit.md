# Harness-altitude audit

**The failure mode** (#615, proven twice by #608): a unit harness that
constructs its own inputs cannot see bugs that live in the gap between what it
constructs and what the pipeline actually produces. `ModuleVcGeneratorTests`
called only `TrulicParser.Parse` — no semantic analysis, no binder scope from a
real declaration — so every fixture was a hand-typed AST with the subject
conveniently at function-parameter level. Two soundness defects (a false
`Verified` and a spurious `Failed`) were invisible to it and surfaced the
moment a pipeline-level fixture (`MatchExhaustivenessPipelineTests`) existed.

This is the **wrong altitude** axis of
[the unfalsifiable-surface taxonomy](unfalsifiable-surface-taxonomy.md). Ask its
question of every row below; AGENTS.md § Testing guidelines states it.

**Why altitude matters here specifically.** Production runs
`SemanticAnalyzer.Analyze` and **aborts on analysis errors before any
verification phase runs** (the post-analysis error gate at the top of
`VerifyRunner`'s pipeline). `AnalysisResult.Modules` returns the *original*
module ASTs — the UFCS-rewritten set is internal to `SemanticAnalyzer.Analyze`
and never escapes it — and `ModuleVcGenerator` performs its own
`UfcsRewriter.RewriteModule` at the start of its run, so parse-only fixtures do
*not* differ from production in AST shape. What they skip is the **gate**: a
parse-only fixture can be a program analysis would refuse, which the shipped
pipeline would never verify — so a component's behaviour on it is
untestable-in-production territory, and an assertion about it pins nothing a
user can reach. And they skip everything downstream of VC generation (emit,
Roslyn, execution), which is where #608's two soundness defects became visible.

## Audit: Trulic.Verification.Tests classes that parse source

The population is every class in `Trulic.Verification.Tests` that references one
of the parser facade's **module** entry points, and `HarnessAltitudeAuditTests`
derives both halves from an owner rather than from this table. The entry points
come from `TrulicParser` by reflection — the methods that answer with a module,
which is more than one — and the references come from the syntax tree, so a
mention in a comment is not a fixture and a method group handed to `Select` is.
A class that references one and has no row fails, a row naming a class that does
not fails, and both derived columns are the re-taken census. Parse-only is not
automatically a defect: a class unit-testing a pure component on hand-built
inputs is fine *if* nothing it asserts depends on the fixture being a program
production would admit.

**Parse sites** counts references to a module entry point. **Analysis** is
`none` when the class's own nodes name none of `SemanticAnalyzer`,
`VerifyRunner` or `IncrementalDriver`, and `named` when they name one. Neither
value is read through a helper — the census reads each class's own nodes — so
`HarnessAltitudeAuditTests.NoHelperStandsBetweenAClassAndAnEntryPoint` requires
that no type reaching an entry point be anything but a class that declares
tests, and names the offender the day one does. Whether a type declares tests is
asked of its members' attributes, not of its name, so a helper called
`...Tests` is still a helper here — but a TEST class that reaches an entry point
through a `using` alias is outside both the signal and the bound, which the
§ "What holds this file" states as a measured residual. `named` remains weaker
than it looks: a class naming
`VerifyRunner` in one method and hand-building fixtures in another reads `named`
too, so the Note carries what the entry point gates. **Risk** is the judgement
the derivation cannot take: `high` means the class asserts on VC or discharge
outcomes that production computes from analyzed modules.

`MatchExhaustivenessPipelineTests` is the altitude-correct pattern this table is
measured against — parse → analyze → emit → Roslyn → execute from source on disk
— and it is not a row, because it reaches no entry point of its own. The
remediation guidance below is where it is named.

| Class | Parse sites | Analysis | Risk | Note |
|---|---|---|---|---|
| `RefusalCensusTests` | 1 | named | low | The rejection cause controls assert analysis admission before real-engine results; the corpus and cause fixtures run through `VerifyRunner` |
| `RunnerHistoryRootTests` | 1 | named | low | Gates legal fixtures with `SemanticAnalyzer.Analyze` before the runner; the error fixture checks the analysis exit without discharge, and query controls recheck actual SMT queries |
| `PrivateRejectionEvidenceTests` | 1 | named | low | Scaling fixtures assert clean semantic analysis before the obligation and documentation owners run; the subject-evidence matrix tests their recorded-call predicate directly |
| `DocEvidenceIdentityTests` | 4 | named | low | Direct projections require clean analysis; claim references use real verification results, and unsupported syntax has explicit rejection assertions |
| `ExternMetadataCoverageTests` | 1 | named | medium | Runs `SemanticAnalyzer.Analyze` and rejects analysis errors before synthetic row-state coverage; exact owner and XML assertions isolate metadata admission without host execution |
| `CallInliningTests` | 1 | named | low | Every case but one runs `VerifyRunner` and asserts the fixture is analysis-clean first, the soundness lever among them; the one parse feeds the single question no analysis-clean module can ask, a recursive callee, which TRULIC2038 refuses before the encoder sees it, and the test names that where it is used |
| `ConstructedOuterLandingTests` | 1 | named | low | The test checks semantic analysis before `VerifyRunner` checks the outer rejection and its missing witness. |
| `DecimalConversionProofTests` | 1 | named | low | Builds and analyzes each fixture in the test class before interpreter replay; the shared assertion checks the recorded evidence and exact rejection dimensions. |
| `AuditVerdictPinTests` | 1 | named | low | Every case runs `VerifyRunner` and asserts the fixture has no error diagnostic first; the one parse re-reads that same fixture to ask Z3 directly, because the pipeline samples the claim Z3 refuses (#922) and Z3's own refusal is the half being pinned |
| `LetConstantProofTests` | 2 | named | low | One fixture, held as a constant: the first case runs `SemanticAnalyzer` over it and asserts no error diagnostic and that every `let` is an `Integer`; the two proof cases parse that same constant to discharge its claims directly, the past-32-bit one Verified and the wrap Failed (#1241, D1) |
| `TableConversionEncodingTests` | 1 | none | low | One fixture: it builds the module's analysis to read the conversion the typed table records at two return values, and encodes each one directly; the analysis is the subject, not a gate on the fixture (#1241, AC4) |
| `EncoderTermKeyTests` | 1 | named | low | The one parse feeds the payload case, which asserts the fixture analyses clean before it encodes the alias `check` directly; the test reads the encoder's own axioms after a collection, which no outcome shows |
| `MatchEncodingTests` | 1 | named | low | Every pipeline case runs `VerifyRunner` and asserts the fixture is analysis-clean first; the one parse feeds the soundness pin, which reads the encoder's own axioms rather than an outcome |
| `MutationBatchTests` | 1 | none | low | The one parse feeds the scope cases, which read module names, imports, error names and extern signatures to compute a variant's scope and assert no verdict; every verdict case builds its baseline through `MutationBaseline.Run`, a green verify run (#1014) |
| `WarmBaselineReuseTests` | 1 | named | low | Gates every fixture with `SemanticAnalyzer.Analyze` before exercising `IncrementalDriver.CaptureMutationBaseline`, `LiveMutationPlanner`, and `HostSourceStamps` (#1463) |
| `TransitionChainGeneratorTests` | 1 | named | low | Every case parses once and asserts the fixture analyses clean, rows included, before generating the guarded-chain claims (#744); a shadowed arrow and an `otherwise` no input reaches are both programs analysis admits, so the defects it pins are ones a build reaches |
| `TransitionClaimTests` | 1 | named | low | Every case parses once and asserts the fixture analyses clean before it discharges a transitions block's claims (#744, §6.9.6), so a proven, failed or refused claim is one a build reaches |
| `TransitionOutcomeReachabilityTests` | 2 | named | low | A shared helper asserts clean analysis before the complete pipeline; exact dead/live outcomes cover command/fact and delegated entry domains; emitted fact identity distinguishes shadowed, resolved and qualified heads |
| `UnionValueEncodingTests` | 2 | named | low | Same: each fixture analyses clean before the payload-free variant, its equality, `with` and `is { … }` rows are discharged |
| `PayloadCaseNamedLikeAFunctionTests` | 2 | named | low | Same: each fixture analyses clean before Z3, the sampler and a transition claim discharge a call of a function named like a case of its union (#744; Codex 4408706838) |
| `GuardCoverAgreementTests` | 3 | named | low | Every case runs `VerifyRunner` and asserts no error but TRULIC2097, so each fixture is analysis-clean on the side the proof answers; one parse counts the guarded matches and one checks the union fixture before the run, so the expected number of proof rows comes from neither tier (#605). A third pins the whole analysis answer for a guarded match with and without a dropped duplicate case, before the proof runs. Two theories pin the proof's answer where an alias `check` or an integer width decides it |
| `ModuleVcGeneratorTests` | 11 | named | high | The proven case (#608); the pipeline complement exists (`MatchExhaustivenessPipelineTests`) but the unit corpus still feeds raw ASTs. The one analysis call asserts that analysis refuses a union clause, whose missing obligation is the case |
| `ModuleVcParallelTests` | 1 | named | high | Gates its fixture with `SemanticAnalyzer`, then asserts degree 4 matches degree 1 on VC results and diagnostics |
| `DecisionTableGeneratorTests` | 5 | named | high | `ResolveColumn` classification is asserted on fixtures never gated as analysis-clean — a refused program's columns are ones production never classifies. The one `SemanticAnalyzer` case shows that analysis refuses a bare name over a column (#674); the case beside it feeds that refused program to the generator on purpose, to pin that a bare name never narrows a column. A third case gates its fixture, a `let` from a rejecting call that analysis leaves untyped, as error-free and asserts the table claim is `Refused`. The rating now also covers the string-length soundness pin (#897): two of its six cases assert a DEAD row, and the dead-outcome rule (TRULIC3022) fails a module with a dead row, so those two cannot be lifted. `ExamplesCorpusTests` holds the positive direction at pipeline altitude |
| `RefinedAliasConstraintTests` | 11 | none | high | Alias-chain fixtures are easy to write in shapes analysis would refuse (broken chains, conflicting checks), and none of the eleven is gated |
| `RejectionProducibilityTests` | 4 | none | high | Rejection contracts are easy to declare in analysis-refused shapes; the effective sets come from the generator's own helper, so the exposure is the gate, not a different AST |
| `RejectionWitnessIndexTests` | 6 | none | high | Same exposure as the row above, over the witness index |
| `RejectionCompletenessOwnerTests` | 2 | named | low | Analysis admits the imported clauses and diagnoses the unused local kind. The local spelling test then compares completeness below the analysis gate. |
| `RejectionValueCompletenessTests` | 1 | named | low | Analysis admits each private function before the VC checks potential value kinds; `RejectionValueEvidenceTests` executes the public and private caller controls |
| `RejectionEvidenceOrderTests` | 1 | named | low | Analysis admits each crossed explicit/value fixture before the VC checks SAT, UNSAT and unresolved evidence; `RejectionRound2Tests` executes the saved private caller regression |
| `LandingGateTextTests` | 1 | named | low | Parses and analyzes the real landing policy corpus before checking diagnostic text |
| `RationalEvidenceConsumerGridTests` | 3 | named | low | Real Rational consumer questions use analyzed source and admitted witness evidence |
| `RationalMutationTests` | 2 | named | low | Mutants are generated, retyped and executed through the production pipeline |
| `RationalProductionTests` | 30 | named | medium | Mixes analyzed fixtures with direct-owner controls; the reciprocal match explicitly asserts analysis rejection and tests only the component backstop. `RationalVerificationPipelineTests` and `CompileCommandTests` provide admitted pipeline complements |
| `RationalOperationalEvidenceTests` | 8 | named | low | Analyzed arrow and seed fixtures pin operational outcome reasons and mandatory errors; other controls exercise resource loss directly. `CompileCommandTests` covers the admitted public pipeline |
| `ExactRationalRegressionTests` | 1 | named | low | Retained independent Rational cases execute production arithmetic; allocation parses, analyzes, emits and executes patterns/money.trulic through its owning test class |
| `ListSequenceSortTests` | 2 | named | high | Asserts `Verified` against `Refused` per encoder member (#729, ADR-0028) on legacy ungated fixtures; the added exact-numeric boundary fixture is analyzed — the outcome pair production computes from analyzed modules |
| `IntrinsicProofRefusalTests` | 1 | named | high | Gates its seven-intrinsic fixture with `SemanticAnalyzer` before asserting the exact `Refused` outcomes |
| `IntegerRemainderVerificationTests` | 2 | named | high | Gates all legal `.mod`/`.rem` proof and sampling fixtures with `SemanticAnalyzer` via `RunDispatch`; the three `requireClean: false` / direct-sampler zero-divisor controls deliberately bypass `TRULIC2053` to pin Z3's `DivisionByZero` obligation under `CurrentPathGuard()` and the sampler's zero-divisor counterexample |
| `ClaimScopeTierAgreementTests` | 7 | named | medium | Runs each discharge tier and asserts which names resolved; the retyped-shadow fixtures are analysis-clean, while the older fixtures have no gate |
| `ModuleVcEnumerationConsistencyTests` | 6 | none | medium | Enumeration-count invariants asserted on ungated fixtures; a count proven on a program analysis refuses pins nothing reachable |
| `EntityIdentityProjectionTests` | 6 | none | medium | Identity projection over raw entity decls |
| `FunctionCheckAssumptionTests` | 5 | named | medium | Check clauses are code roots the analyzer touches; the #979 fixtures go through `DischargeAnalysed`, which runs `SemanticAnalyzer` and asserts the fixture is error-free, while the older #499 fixtures still parse alone |
| `GuardClauseProofPipelineTests` | 2 | named | high | Gates both source fixtures with `SemanticAnalyzer`, then uses `VerifyRunner` over files and asserts exact proof states and failure reasons |
| `FieldAliasCheckAssumptionTests` | 2 | none | medium | Alias checks reached through a field projection (#946) are the same code roots, over fixtures no gate admits |
| `CrossModuleAliasDischargeTests` | 2 | none | medium | Cross-module resolution is analysis work |
| `ExternTaintDischargeTests` | 1 | none | medium | Same, over extern taint |
| `MutationRunnerTests` | 2 | named | medium | Asserts distinguishability outcomes and the analysis-rejection gate's counter over baselines built from an ungated fixture. The second parse builds the open-match variant of the raised-warning tests (#1276) and runs `SemanticAnalyzer.Analyze` on it first,, so the variant is one the shipped analysis accepts |
| `MutationProofAndEquivalenceTests` | 15 | named | medium | Baseline fixtures run through `MutationBaseline.Run`, and the internal-error fixture is analysis-clean; the direct extern-taint fixture isolates a component state the gate prevents because an extern caller must reject `ExternFault` while the prover fragment excludes rejecting functions |
| `ProofConjectureDispatcherCancellationTests` | 1 | none | medium | Asserts that a non-cancelled run discharges every claim, on a fixture gated for parse errors only |
| `ProofConjectureDispatcherParallelTests` | 1 | named | high | Gates its fixture with `SemanticAnalyzer`, then asserts degree 4 matches degree 1 on claim order, verdicts, and cache write-back |
| `ProjectionDomainAxiomTests` | 3 | named | low | Pure-component contracts over the parsed shape |
| `RecursiveEnvelopeDetectorTests` | 1 | none | low | Same |
| `SmtDefectFreedomTests` | 1 | none | high | Asserts discharge OUTCOMES — `Verified` against `Refused` per fixture, integer and `Decimal` alike — on fixtures no gate admits, which is the exposure `ListSequenceSortTests` carries the same label for |
| `DecimalDomainTests` | 1 | none | high | Same shape: the differential runs `ProofDischargeEngine.Discharge` and asserts `Verified` against `Refused`. The bound rows beside it are pure-component and would be `low` on their own |
| `SamplerBoundaryTests` | 1 | named | high | Runs both quantified tiers and asserts the verdict pair per fixture. Every fixture goes through `Analysed`, which runs `SemanticAnalyzer` and asserts it reports no error, so the gate production applies is applied here too; the risk stays `high` because the assertions are still discharge outcomes |
| `ProofDischargeEngineTests` | 1 | none | low | Same |
| `UnsatCoreEvidenceTests` | 3 | named | high | Gates its source fixture with `SemanticAnalyzer` before it asserts the discharge verdict; its direct two-obligation solver fixture isolates core membership |
| `CallerCreditFallbackTests` | 5 | none | low | Exercises caller-quote formatting and conservative secret propagation with synthetic call records and parsed public declarations, including deliberately unavailable references; it does not assert that the fixtures pass the verification pipeline |
| `OutcomeObligationTests` | 1 | named | low | Runs the outcome and caller-credit cases through `VerifyRunner.RunFiles`; the nested own-input call fixture also parses once and asserts that semantic analysis reports no errors before the pipeline run |
| `OutcomeReachabilityTests` | 2 | named | high | Asserts the per-outcome reachability answers behind proof credit and the dead-outcome rule (#1276), the outcome keys and the facts Z3 used; every single-module fixture goes through `Parse`, which runs `SemanticAnalyzer` and allows only the missing happy-path row (TRULIC3001), and every multi-module system (the name-collision cases of review B8 and N12) goes through `ParseSystem`, which applies the same gate to the whole system, so the risk is the answers themselves, not the gate |
| `DeadOutcomeRemovalTests` | 9 | named | low | Every rewrite goes through `DeadOutcomeRemoval.Rewrite`, which analyses each source itself, rewrites only a system that analyzes clean and edits only where it stays clean. Five parses feed `DeadOutcomeRule.Run`, to show the rule does fire on a fixture the rewrite leaves as written or to take the finding `Plan` reads; one reads the condition `CannotFail` judges, which no analysis needs; two check that the short chain fixtures analyze clean; one goes through `SemanticAnalyzer.Analyze` to pin the one analysis error (a name declared twice) for which the rewrite leaves the system as written (#1276) |
| `DeadOutcomeRuleTests` | 4 | named | low | Every other case runs the whole pipeline through `VerifyRunner.RunFiles` and pins the whole diagnostic. The one parse feeds `DeadOutcomeRule.Run` a module that declares one function name twice, which analysis refuses on purpose: it is the module mid-edit the editor hands the rule, and the test pins that the rule leaves both out and still asks the rest (#1276). The other two feed it programs analysis accepts (`DeadElseSource`, and the span fixtures, three of them the pipeline cases' own sources): one pins that a cancelled run stops the query in flight, the other the span each finding's dead code covers, which the pipeline's diagnostics do not carry; the fourth checks chain anchors and whole dead spans on an analysis-clean module |
| `RowSuggestionTests` | 2 | named | low | Suggestion execution cases run the whole pipeline through `VerifyRunner.Run` and pin the whole diagnostic list, the suggested rows and the rewritten source; `Rewrite` analyses the system itself and inserts only into one with no error besides TRULIC3005. The two parser references supply function and alias planning fixtures that pin insertion placement and text (#1276 Q2) |
| `ReachabilityDomainParityTests` | 6 | named | low | Compares the proof's input assumptions with the reachability domain for every claim of a corpus (#1276). The inline fixtures are gated with `SemanticAnalyzer.Analyze` and must have no error; the shipped examples are the corpus `ExamplesCorpusTests` holds clean; and an E2E probe joins only when it parses and analyzes with no error, so no system analysis refuses is compared |
| `DocClaimStatusMapTests` | 2 | named | low | Gates every fixture with `SemanticAnalyzer.Analyze` before folding rows; the gate refused three proof-only fixtures for having no happy-path verification when it was added |
| `DocMutationRedactionTests` | 2 | none | low | Pure-component: reads the parsed declarations' tags (which field, parameter and return redact) and, for the position fixture, the variants the generator makes of its source; every assertion is on the projected text, and none depends on the fixture being analysis-clean |
| `DocTrustEntriesTests` | 1 | none | low | Pure-component: maps hand-built verification rows and a baseline text onto the parsed declarations' names and claim labels, which is all a trust entry reads; no assertion depends on the fixture being analysis-clean |
| `TransitionCoverageStatusTests` | 1 | none | low | Pure-component: folds hand-built arrow-reachability rows into the doc status map against the parsed block's arrow locations, which is all the "uncertified" key reads (#744); no assertion depends on the fixture being analysis-clean |
| `ProofRefusalPredicateTests` | 8 | named | low | Reaches `ExternTaintAnalyzer.Analyze`, which is not the semantic gate; the map-field division fixtures assert they are analysis-clean first, and the other fixtures are ungated like the rows above. Two parses feed the taint analyzer and the predicate one module, to pin that they agree on an extern call in a dropped arm and in an `if`-bodied arm |
| `SmtEncoderTests` | 3 | none | low | Unit-tests the component itself — the encoder takes built VCs |
| `ConjectureSamplerTests` | 5 | none | high | Asserts sampler outcomes and their messages per fixture, on fixtures no gate admits. The gate `SamplerBoundaryTests` carries cannot be added here as the suite stands, because almost every fixture declares a `conjecture` and no `verify` row and `SemanticAnalyzer` refuses it with `TRULIC3001` (no happy-path verification). Measured once, by hand, while [#991](https://github.com/trulic/trulic/pull/991) was in review — none of these three figures is re-taken by a gate, so read them as a report rather than as a census: 70 `conjecture` blocks, one `verify` row, 73 reddened tests. Closing it means a happy-path row per fixture, each a claim this suite never executes, or moving the suite to pipeline altitude, which is the remediation this table names below |
| `ConjectureSamplerRoundedDivisionTests` | 1 | named | high | Asserts sampler outcomes and defect messages. Most fixtures pass the `SemanticAnalyzer` error gate; the division-by-zero and overflowing-quotient fixtures intentionally bypass it because analysis rejects the inputs that expose those runtime defects |
| `ConjectureSamplerMatchTests` | 2 | named | low | Gates every fixture in two halves before it samples: `SemanticAnalyzer.Analyze` must report no diagnostic of ANY severity, and `VerifyRunner` must emit, compile and run the fixture's happy-path `verify` row to `Verified`. Two halves because neither sees the other's refusal: `TRULIC2102` is a WARNING, so a severity-filtered gate passes it, and a lowering failure is raised by the host compiler, which `Analyze` never reaches at any severity. `TheGate_RejectsAFixtureTheEmitterCannotLower` drives the analysis half. The gate the row above it cannot carry is carried here because each fixture declares a happy-path `verify` row beside its `conjecture`, which is what `TRULIC3001` asks for |
| `ParallelDischargeTests` | 1 | none | low | Same |
| `TableSiteCoverageConvergenceTests` | 4 | none | low | Same |
| `ExecutionStageTests` | 1 | named | low | Drives the stages through `VerifyRunner` and gates its fixture with `SemanticAnalyzer.Analyze` |
| `IncrementalDriverTests` | 1 | named | low | Exercises `IncrementalDriver`, which analyses before it verifies |
| `MutationRatchetTests` | 2 | named | low | Checks fixture analysis before baseline and visibility measurements |
| `MutationEvidenceTests` | 1 | none | low | The source constructs a mutation value for a pure DTO projection; no proof, execution or semantic verdict runs. Complete enum mappings and provenance fields are the subject. |
| `SampledConversionTests` | 10 | named | low | Comparison fixtures pass semantic analysis and emitted/executed controls provide an independent oracle. The conversion-kind grid builds a type analysis as its subject, rather than verifying that fixture. |
| `SampledEquivalenceTests` | 22 | named | low | Source fixtures pass semantic analysis before the shared comparison mechanism; tests distinguish equivalence, counterexamples and refusal, and preserve the complete migration population. |
| `ClaimCrossCheckTests` | 1 | named | low | Every fixture passes `SemanticAnalyzer.Analyze` before the forall dispatcher runs it; a seeded encoder fault makes Z3 answer wrongly, and the tests pin the run's dispute and the exact `TRULIC3024` message; every replay kind's verdict is pinned as a table (#1049) |
| `CrossCheckProbeTests` | 3 | named | low | Each probe and the examples corpus pass `SemanticAnalyzer.Analyze` before the dispatcher runs them; every Z3 answer on a probe must be confirmed by the run, and a seeded encoder fault must show on the probes (#1049) |
| `RoundingTieGridTests` | 1 | named | low | Every generated fixture passes `SemanticAnalyzer.Analyze` before the forall dispatcher runs it; each rounding mode's decision point goes through Z3, the expected value comes from `decimal` rounding, and the run must confirm Z3's answer (#1261) |
| `EquivalenceCrossCheckTests` | 4 | named | low | Both versions pass `SemanticAnalyzer.Analyze` before the equivalence checker compares them; a seeded encoder fault makes Z3 answer wrongly in each direction, and the run must catch it (#1049), including at an input a parameter's alias refuses |
| `SharedDefectEquivalenceTests` | 7 | named | low | The comparison helper gates both versions with semantic analysis; ordinary-claim controls retain defect-freedom, and asymmetric fault domains must remain distinguishable or refused. |
| `ModuleAnalysisTests` | 59 | none | low | `ModuleAnalysis` *is* the resolution layer, so the parsed shape is its subject |
| `ClaimEntryNamingOwnershipTests` | 1 | named | low | Gates its fixtures with `SemanticAnalyzer.Analyze` before the assertion |
| `SlotObligationTests` | 1 | named | low | Same, naming the abort in `VerifyRunner` as the reason |
| `ListBuilderProofTests` | 1 | named | low | Each generated fixture asserts its complete semantic error set before the production verification runner. |
| `GenericPayloadReviewTests` | 2 | named | low | Pipeline fixtures assert the complete analysis error set; recorded slot fixtures inspect the binder independently. |
| `StoredContainerAliasLandingGridTests` | 1 | named | low | Proof fixtures pass semantic analysis; separate diagnostics pin the refusal of implicit sibling sources. |
| `GenericPayloadProofTests` | 2 | named | low | The constructed-`Some` fixtures assert clean semantic analysis before the production verification runner reads them from disk; the earlier cases run `VerifyRunner` alone. |
| `ProofRowTypeTests` | 1 | named | low | Gates its fixtures, and runs `VerifyRunner.Run` over a directory for the pipeline tier |
| `PurityGateTests` | 1 | named | low | Parses only to READ a stdlib module's import list, so the copy step names the files the run needs; every assertion goes through `VerifyRunner.Run` over real stdlib sources and refuses any analysis error |
| `UnorderableSortRefusalTests` | 1 | named | low | Runs `VerifyRunner.Run` over a directory for every cell, and gates the one below-analysis fixture — the exit it measures is one the language now answers first (#908) |
| `EncoderTypeContextTests` | 1 | named | low | Same |
| `EncoderTypeMessageTests` | 1 | named | low | Gates the production message fixture with `SemanticAnalyzer.Analyze` before `VerifyRunner.Run`, and pins the analysis refusal of list arithmetic; its direct tests use hand-built expressions |
| `ForallBindingTypeTests` | 7 | named | low | Same |
| `ImportQualifierSpecificationBlockTests` | 2 | named | low | Same, and the verification-outcome differential is what sees the mis-strip (#593) |
| `DecoratedClauseVcTests` | 3 | named | low | Gates its fixtures with `SemanticAnalyzer.Analyze` and runs the generator on the analysed modules, the expanded decorating block included, as the pipeline does |
| `AliasValueProjectionTests` | 1 | named | low | Gates each fixture with `SemanticAnalyzer.Analyze`, which may report only the missing happy-path row, before it discharges a claim over an alias's `.Value` (#751) |
| `DecimalProductScaleTests` | 1 | named | low | Same gate before it discharges a claim over a `Decimal` product whose scale can pass 28 places (#751) |
| `AliasLandingProofTests` | 1 | named | low | Every case runs `VerifyRunner` from source on disk; the one parse builds a `forall` `rejects` row with a payload, which source cannot write, to pin the encoder's own refusal (#751) |
| `DecimalPrecisionTests` | 1 | named | low | Gates each fixture with `SemanticAnalyzer.Analyze`, which may report only the missing happy-path row, before it discharges a claim over `Decimal` arithmetic the host can round (#751) |
| `LandingRunFailureTests` | 5 | named | low | Four cases run `VerifyRunner` from source on disk; five parse a module the gate proves to state a run that throws at a landing, which no proof the gate makes today produces, so the soundness alarm has a case, an alias's throw and a record guard's alike, and so do the two rules that keep it quiet: a throw where the gate proved no landing of that alias, and a pair whose landings the gate did prove beside an unproven one elsewhere (#751) |
| `SamplerRecordTests` | 1 | named | low | Gates each fixture with `SemanticAnalyzer.Analyze`, which may report only the missing happy-path row, before it samples a claim over a drawn record directly; one case runs `VerifyRunner` from source on disk to pin that the pipeline samples a record claim Z3 refuses (#751) |
| `RecordCheckAssumptionTests` | 1 | named | low | Gates each fixture with `SemanticAnalyzer.Analyze`, which may report only the missing happy-path row, before it discharges a claim over a record whose checks the proof assumes (#751) |
| `RestatedGuardBindingTests` | 2 | named | low | Gates each fixture with `SemanticAnalyzer.Analyze`, which may report only the missing happy-path row, before it reads the landing a nested or an indexed `with` path builds directly, to pin that no guard restates a check over a field the path rebuilds and no remedy spells it bare (#751, review N3; the indexed path, Codex round 3 on #1286) |
| `SamplerLandingTests` | 1 | named | medium | Two cases run `VerifyRunner` from source on disk; the one parse samples a landing in a lambda directly, a state the landing gate's `TRULIC3020` on that landing keeps out of a build today, so the sampler's own reading of it (a counter-example, not a rejected input) has a case (#751) |
| `HostRoundingBoundTests` | 1 | named | low | Gates its fixture with `SemanticAnalyzer.Analyze`, which may report only the missing happy-path row, before it discharges the claim that the host's relative rounding bound proves (#751); the sampled host arithmetic beside it parses nothing |
| `DecimalContractPinTests` | 1 | named | low | Every case runs `VerifyRunner` from source on disk; the one parse re-reads the halving fixture that run admitted to ask Z3 directly, because the pipeline hands the refused product to the sampler and Z3's own refusal is the half being pinned (#751) |
| `TrulicCoverageTests` | 2 | named | medium | One parse supplies the command/fact fallback CC fixture; the fact branch injects an AST-only payload because parsed fact fallback syntax is refused (`FallbackPayloadComplexity_IsCountedOnceAndReported`). The other parse emits a body with each arm-body kind and reads every `__line` store in the emitted C# against the statement-end map (`EveryStatementLineTheEmitterStores_HasAStatementEnd`, #1281 review B2): a property of the emitted code over every statement position, which no run's line map shows, while the two whole-map pins beside it run `VerifyRunner` from source on disk |

Not audited class-by-class: `Trulic.Compiler.Tests` (its analyzers are the
stage under test, so parse-only is usually the right altitude there) and
`Trulic.Lsp.Tests` (runs against the in-memory workspace, which analyzes).
When a defect lands in their gap, record it in the section below rather than
in this table: this table's rows are derived from one project, so a foreign row
fails the gate instead of extending it.

## Defects that landed in the unaudited gap

The findings below lie outside the derived audit. They include the #979 audit
and the contextual receiver oracle corrected with #655. They live here because
that table's population is DERIVED from `Trulic.Verification.Tests`: a row for
anything else is a row the census cannot take, and adding one would fail the
gate rather than extend it. Same five columns, so the two read as one shape.

| Class | Parse sites | Analysis | Risk | Note |
|---|---|---|---|---|
| `SelfReceiverMemberAgreementTests` | — | named | low | The receiver oracle holds the same capabilities as the transition. A pure oracle could refuse a contextual call before receiver resolution, masking disagreement. `TransitionCapabilityThreadingTests` checks the capability relation and executes host-supplied values. |
| `ConfigSeverityOverrideWireTests` | 0 | named | low | The `Trulic.Lsp.Tests` premise holds: the pin reaches the publish payload through `TrulicLanguageServer.BuildMergedDiagnostics`, so the workspace analyses the fixture. The gap is a different altitude question — whether an assertion sits on the seam a fix would change, which no column here measures |
| `TaintAnalyzerTests` | 3 | none | medium | The `Trulic.Compiler.Tests` premise holds for the subject and not for the ASSERTION width: parse-only is the right altitude for an analyzer, and an empty-diagnostics assertion over a fixture that also reaches an unrelated rule reddens for that rule instead of for the one it is about |
| `vscode-extension/src` | 0 | none | medium | Not in either unaudited project, and on no row anywhere: no test executes `extension.ts`. It imports `vscode` at module scope and the test setup declares no alias for that module, so the receive path is reachable only through the vscode-free modules it delegates to. Unpinned by decision, and Phase 5 of `docs/planning/audit-2026-09-remediation-plan.md` owns the seam |
| `GuardedArmExhaustivenessTests`, `ValueMatchExhaustivenessTests` | 2 | none | medium | Two silence tests put the match in a lambda body and named an untyped subject as the reason. The subject is typed from the receiver; the coverage rules did not enter the lambda at the time (#610), so the stated reason was never exercised. Both tests were replaced when the rules entered the lambda, and `MatchInALambdaBody_IsJudgedAsOneLevelOut` and `MatchInALambdaBody_IsReported` pin the lambda now |
| `LiveDecorationsWireTests`, `TrulicReferencesWireTests` | 0 | none | high | Neither analysed nor parsed anything, so both columns above read as low exposure and the defect was in neither: two classes serializing through one process-global instance raced its configuration, and the shape they raced into was the one a fix produces, so an intermittent red read as the defect being fixed. Measured at 4 reds in 120 filtered runs. What the file measures is a fixture's altitude; what bit here was SHARED STATE between assertions, on an axis with no column |

These entries cover an oracle with the wrong capability scope, assertion-width
limits, unreachable coverage and shared state. The parse-site counts are
one-off measurements, not a census this table re-takes. The receiver-oracle row
instead cites the tests that check the corrected scope and runtime behavior.
See § "What holds this file, and what does not".

`ModuleAnalysisSetTests`, `TemporalMemberAnalysisTierTests` and
`BinderTierIndependenceTests` test analysis ownership inside the excluded
compiler component tier. Their fixtures do not enter the verification engine.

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

## What holds this file, and what does not

**Gated.** `HarnessAltitudeAuditTests` derives the population from the test
project and compares it against this table as a set, both directions, re-taking
the parse-site count and the analysis signal per row. The entry points are read
off the facade, so one added there joins the sweep with no edit here. The three
analysis entry-point names are held against the source that declares them, and
against the relation they stand for — each must be, or must reach,
`SemanticAnalyzer` — so a rename or a rewiring fails here rather than turning
every row `none`. Only a type declaring tests may reach an entry point, so the
helper the remediation guidance asks for cannot arrive unseen. The references
themselves are read through the facade's own name and through any file-local
`using` alias of it, so an aliased receiver is not an escape. Each extractor
asserts a floor, because a walk that quietly stops matching would turn this gate
green over an empty population. Every test type named anywhere in this file,
outside a link to another repository, resolves to a type the projects compile
(`CitationIntegrityTests.EveryCitedTestTypeExists`).

**Cited, not gated.** The failure mode, the analysis-gate reasoning and the
remediation guidance point at `VerifyRunner`, `SemanticAnalyzer` and
`ModuleVcGenerator` by name. [Verification fixtures](../agents/testing.md#verification-fixtures)
states the rule this table is the worklist for.

**Neither, and knowingly so.** The `Risk` and `Note` columns are judgement. A
row whose risk is wrong reads exactly like one whose risk is right, and nothing
re-takes it. The three names the `Analysis` column reads are a
judgement about which types run the analyzer over a fixture, not a derived set,
and the fourth is not hypothetical: `MutationRunner` reaches `SemanticAnalyzer`
and is named by six of the classes below, none of which the column credits for
it. A class whose only route to the gate is that runner reads `none`. And the
column reports what a class NAMES — `named` does not prove the fixtures under an
assertion were analysed, and `none` proves only that this class does not name an
entry point itself.

**`none` does not mean "does not reach the gate", and the gap is measured.** The
parse census resolves an aliased receiver; the analysis signal does not. A class
that reaches `SemanticAnalyzer` through `using Gate = …` names no entry point of
its own, reads `none`, and the helper bound does not look at it, because that
bound asks whether a type declares tests and this one does. So the column's
load-bearing value is a floor: `none` proves the class does not name an entry
point, and nothing more. Closing it is the same alias resolution the parse side
already carries.

**Neither, and knowingly so — the second table.** § "Defects that landed in the
unaudited gap" is hand-kept from end to end. `TestingDocuments.RowsUnder` stops
at the next heading, so no gate reads it: its rows are not a population anything
derives, its `Parse sites` counts are not re-taken, and the next defect landing
in the gap fails nothing — which is the same
class of exposure the first table was built to escape, taken deliberately,
because the alternative is a derived population spanning all test projects and a
surface with no C# classes at all —
which is a gate this file's own § "Remediation guidance" does not ask for. What
holds it is that each row states a fact a reader can check in one step.

The derived audit stops at `Trulic.Verification.Tests`. The second table also
names compiler, E2E and LSP tests and `vscode-extension/src`; nothing gates that
half of the audit.

Refs #864, #615, #608, #593, #729.
