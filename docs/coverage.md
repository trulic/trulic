# Source Coverage

Trulic measures coverage at the **`.trulic` source level**, from the
verification runtime's own execution records — not by instrumenting the
generated C#. `trulic compile` can write the result as Cobertura XML, the
interchange format existing .NET coverage pipelines already consume.

```bash
trulic compile --report cobertura=coverage/trulic.xml
```

**A report over nothing reports 100%.** A Cobertura report with
`lines-valid="0"` carries `line-rate="1"`, which every coverage threshold reads
as passing. Inspect the denominator even when the build has no evaluated rows.
(A tree with no `.trulic` file at all is the config error
`TRULIC4014` and writes no coverage report.) Read `lines-valid`
before the rate: zero means the report covers nothing, not that everything is
covered. The build says so itself — the verdict line and a JUnit or TRX report
both carry `0 rows evaluated …` — so a green report and a silent console never
travel together.

## Generated evidence blocks

The generated Markdown, HTML and JSON pages also show coverage, mutation and CC
per owner and module. Coverage uses each outcome's strongest evidence kind;
mutation uses the stored per-variant verdicts. [Rendered evidence](language-reference.md#612-mutation-analysis)
places the figures and links the row and claim references of matrix cells.
Checked declarations retain canonical `check:` identities apart from same-named
functions. A reference names the recorded row or claim host, entry and kind;
the owner that receives coverage credit remains separate.
`DocEvidenceIdentityTests` and
`EvidencePersistenceTests.PersistedCheckedAliasAndSameNamedFunction_RetainDistinctWholeEvidence`
protect these joins and unchanged-build persistence.
Externs with declared Trulic checks also have function evidence owners at the
existing extern CC of one. Their modeled outcome lists stay empty; opaque
externs without checks have no owner. `DocOutcomeOwnerPopulationTests` and
`EvidencePersistenceTests.CheckedExternOwners_RetainWholeEvidenceWithoutHostCoverage`
protect this population and persisted evidence without host-body credit.
Cobertura carries empty classes for checked externs, with source CC and no
modeled lines or outcomes. Their optional measured JSON figures stay absent.
`ExternMetadataCoverageTests` protects this metadata boundary across row states.
See [the canonical mutation and evidence rule](language-reference.md#612-mutation-analysis),
`EvidencePersistenceTests`, `MutationEvidenceTests` and `DocEvidenceTests`.
Mutation compares shared fault domains, reads the concrete literal behavior
through the supported comparison fragment, then samples refused or unknown
comparisons deterministically. `SampledEquivalenceTests` protects that sequence
and the historical migration identities. An extern-tainted variant remains
row-only, and a refusal stays a real survivor; there is no human acceptance.
Plain arrows remain counted and owe no row; totals identify that subset even
when no row or claim reached it. Cobertura also carries source CC; see [the CC rule](language-reference.md#662-cyclomatic-complexity-cc).

## What is measured

- **Lines**: every executable line of a function body (statements, `check`
  clauses, match arms, table rows, if branches), with real hit counts: how
  many executed verify rows reached the line
  (`TrulicCoverageTests.PartiallyVerifiedMatch_ReportsExactlyTheTakenArm`),
  plus, in Cobertura, the claims that reach it (see
  [What a proof covers](#what-a-proof-covers)). A line counts the rows that
  ran it, read from each row's body-entry record (#1281): one record per call
  of the function, with its arguments, how many `check` clauses it evaluated,
  the last body statement it began and how it left (the value, the rejection
  or the exception)
  (`TrulicCoverageTests.EntryRecord_OfACalleeASiblingsRowRan_CarriesItsArgumentsAndResult`),
  and, for a contextual function, the capabilities it ran with
  (`TrulicCoverageTests.EntryRecord_OfAContextualFunction_CarriesItsCapabilities`).
- **Cyclomatic complexity**: each class carries its executable owner's source CC;
  package and root values sum their classes
  (`TrulicCoverageTests.CoberturaReport_PinsTheWholeDocument`).
- **Transition owners**: commands and fact groups report their arrows, guards, checks and evaluated value roots under the [owner rule](language-reference.md#outcome-owners-and-entry-domains).
- **Check owners**: function, alias, shape and entity checks record a false/true
  pair for every evaluated leaf. Their outcomes use the same obligation as
  body decisions (`TrulicCoverageTests.CheckOwners_RecordEveryLeaf_ThroughSubjectRows`).
  See the [owner and entry-domain rule](language-reference.md#outcome-owners-and-entry-domains).
  Alias-owned rows mark only their conversion as the subject
  (`TrulicCoverageTests.AliasOwnRows_RecordEveryClause_InOneSubject`).
- **`check` lines**: a `check` line counts the rows that reached it. A row
  the first clause rejects counts on the first clause's line and not on the
  next (`TrulicCoverageTests.CheckLine_IsCreditedOnlyByTheRowsThatReachedIt`).
  A row whose input fails its alias before the call reaches no clause and
  counts on no line of the function
  (`TrulicCoverageTests.RowWhoseInputFailsItsAliasBeforeTheCall_CreditsNoCheckLine`).
  A row a `check` rejected counts on no body line, also when the clause calls
  another function
  (`TrulicCoverageTests.CheckRejectionRow_DoesNotCreditBodyLines`,
  `TrulicCoverageTests.CheckRejectedRow_WhoseCheckCallsAnInstrumentedFunction_CreditsNoBodyLine`).
- **`rejects` rows**: a `rejects` row whose body ran counts on the body lines
  it ran, up to the statement it rejected from, also when it passed no
  decision on the way
  (`TrulicCoverageTests.RejectsRowThatLandsWithoutADecision_CreditsTheBodyLinesItRan`,
  `TrulicCoverageTests.RejectsRowThatRejectsThroughACallee_CreditsTheBodyLinesItRan`,
  `TrulicCoverageTests.BodyRejectRow_WithBranchEvidence_StillCreditsBodyLines`).
  The same cut holds for a row that returns early: it does not count on the
  lines after the statement it returned from
  (`TrulicCoverageTests.RowThatReturnsFromAnArm_DoesNotCreditTheLinesAfterTheMatch`).
- **A match arm whose body is not a block** is a statement of its own: a
  row that returns, rejects or throws in it counts on the arm through its
  last line
  (`TrulicCoverageTests.RowThatReturnsFromAStatementArm_CreditsTheWholeArmStatement`,
  `TrulicCoverageTests.RowThatLeavesFromAMultiLineExpressionArm_CreditsTheWholeArmStatement`).
  Every statement whose line a call records has its last line on the map
  (`TrulicCoverageTests.EveryStatementLineTheEmitterStores_HasAStatementEnd`).
- **A row that calls the function more than once** counts on a line only when
  one of its calls ran the line on that call's own outcomes, read from the
  call's span of the row's branch path: two calls on two paths run no line
  that neither ran
  (`TrulicCoverageTests.RowThatCallsItsTargetTwice_CreditsOnlyTheLinesOneCallRan`).
- **A decision inside the statement a call left from**, after that
  statement's first line, counts the call only when the call recorded one of
  the decision's outcomes: a row that throws in an operand before a `match`
  later in the same statement does not count on the `match`
  (`TrulicCoverageTests.RowThatThrowsBeforeADecisionLaterInItsStatement_CreditsNeitherTheDecisionNorItsOutcomes`).
- **Decision outcomes**: each side of an `if` statement or if-expression, each
  match arm and each table row is an outcome of its decision. The decision's
  own line carries `branch="true"` and `condition-coverage` (outcomes taken /
  possible) (`TrulicCoverageTests.PartiallyVerifiedMatch_ReportsExactlyTheTakenArm`,
  `TrulicCoverageTests.IfExpression_WithOneOutcome_ReportsHalfConditionCoverage`,
  `TrulicCoverageTests.IfAndTable_ReportPerOutcomeCoverage`). A match guard is
  a decision of its own (#403): each `&&`/`||` leaf of the guard reports a
  false/true pair, gated on the decisions that reach the match, not on the arm
  (`TrulicCoverageTests.GuardedArm_ReportsGuardOutcomeCoverage_GatedOnTheEnclosingChain`).
- The mapping comes from the emitter's own branch instrumentation (#42), so
  reported ids cannot drift from what the runtime recorded. Ids are unique
  across the whole compiled project, so a helper called inside a verify row
  never credits its outcomes to the caller
  (`TrulicCoverageTests.InstrumentedCallee_DoesNotAliasCallerBranches`).
  A function verified only by `verify … forall` claims is instrumented as
  much as one with rows, so it keeps its decisions: a claim credits the
  outcomes it reaches, not every line of the body, and both outcomes stay in
  `branches-valid`
  (`BranchInstrumentationTests.Function_Whose_Only_Verify_Block_Is_A_Claim_Is_Instrumented_And_Tabled`,
  `TrulicCoverageTests.ClaimOnlyFunction_ProvenClaim_CreditsOnlyTheOutcomeItsWhereReaches`).
- **A row counts wherever it runs** (#1278): every function with a body
  records its outcomes, whether it declares verify rows or not, and a row
  credits each outcome its path takes in every function it runs. A row of
  `Price` that calls `Clamp` takes `Clamp`'s outcomes as by example, and the
  report names the caller's row
  (`CallerRowsTests.ACallersRow_TakesTheCalleesOtherSide_AndTheObligationIsMet`).
  It is a labelled sub-count of by example, not a kind of its own:
  `2 outcomes · 2 by example (1 through callers: Price "Price")`
  (`CallerRowsTests.TheMix_NamesTheCallerCredit_AsASubCountOfByExample`), and
  the function's doc page quotes the calls that took them, under "Verified
  through callers": `Clamp(3) → 3 (via Price "Price": (3) == 30)`
  (`CallerRowsTests.TheQuotes_AreTheCallsOfTheCreditingRows`). A private helper
  with no outcomes or own rows also quotes its callers' verified subject calls
  that returned or rejected (`CallerRowsTests.StraightLineQuotes_RequireVerifiedSubjectIdentityAndAnExit_AndRespectOwnRows`). A quote
  redacts as each page redacts its own rows (ADR-0017): an argument at the
  callee's `@Secret` parameter and an input at the caller's read `[redacted]`
  (`CallerRowsTests.TheQuotes_RedactASecretArgument_AndASecretInputOfTheCallersRow`),
  and so does any argument whose expression at its call site reads a secret:
  a parameter that holds one, a local bound from one, a tagged field or a
  tagged return, through any untagged function between
  (`CallerRowsTests.TheQuotes_RedactAnArgumentThatHoldsASecret_ByItsCallSite`).
  A tagged return counts however the call is written, bare, by its
  qualified name or receiver-style
  (`CallerRowsTests.TheQuotes_RedactATaggedReturn_HoweverTheCallIsWritten`),
  and a `check` clause's calls are call sites too
  (`CallerRowsTests.TheQuotes_RedactATaggedReturn_PassedInACheckClause`).
  A name a pattern binds at a tagged field holds the secret
  (`CallerRowsTests.TheQuotes_RedactAValueAPatternBindsFromATaggedField`),
  and a value whose rendering may show a tagged field reads `[redacted]`
  whole: a string can hold any text, so the end of a field's value cannot
  be told in the text. A rendering may show one when it holds a shape's
  tagged member (`Pin = `), a variant's tagged field by name (`Pin: `), or
  any variant or error kind that has a tagged field, by position or by name
  and at any depth (`Card(…)`, `Credential.Card {`), as §3.1.2 renders them
  (`CallerRowsTests.TheQuotes_RedactARecordPassedWhole_ThatHoldsATaggedField`,
  `CallerRowsTests.TheQuotes_RedactAnArgumentWhoseRenderingMayShowATaggedField`,
  `CallerRowsTests.TheQuotes_RedactAnErrorKindWhoseFieldIsTagged`,
  `DocsCallerCreditTests.ThePages_RedactATaggedFieldInEveryRenderingOfACallersCall`).
  A row's literal reads each value it writes at a tagged field as
  `[redacted]`, on the caller's page and in the quote alike
  (`DocSurfacingAndRedactionTests.ARowsLiteral_ReadsItsTaggedFieldsAsThePlaceholder`).
  Where the call site cannot be read, every argument is redacted.
  **A row credits only what its subject ran.** The subject of a function's
  row is its call of the function; the subject of a transition's row is the
  transition, whose guards and updates make the calls it credits. The row's
  run marks where its subject begins and ends, so nothing is inferred from
  names: the subject's calls, and the calls they make, credit, and a call on
  the row's input or expected side credits nothing, whatever function it
  calls, the row's own included
  (`OutcomeObligationTests.ACallInARowsExpectedSide_CreditsTheCalleeNothing`,
  `OutcomeObligationTests.TheCallsOnARowsInputAndExpectedSides_CreditNothing`).
  The subject's own call of a function the expected side also calls still
  credits
  (`OutcomeObligationTests.TheSubjectsCallOfAHelper_CreditsIt_ThoughTheExpectedSideCallsItToo`,
  `OutcomeObligationTests.ATransitionRowsGuardCall_CreditsTheHelper`), a
  field label or a function that shares a name changes nothing
  (`OutcomeObligationTests.AFieldNamedAsAFunction_LeavesTheSubjectsCallOfItCredited`,
  `OutcomeObligationTests.AFunctionNamedAsAUnion_LeavesItsTransitionRowsCredit`),
  and a call on the expected side runs no line of the row
  (`OutcomeObligationTests.AStepLessCallOnTheExpectedSide_RunsNoLineOfTheRow`).
  A row counts wherever it runs; a claim does not. A proven or sampled
  `verify … forall` credits only the function it is declared on: a proof
  on `Price` whose domain reaches `Clamp`'s then branch leaves that outcome
  owed by `Clamp`. The outcome encoder records the outcomes of the
  function it encodes, not of the callees it inlines, so crediting them
  would take a question per callee. That costs a row, never a pass: the
  build stays red until a row or `Clamp`'s own claim takes the outcome.
- A call to an `extern` ends the recorded path: the host's body is C#, so it
  records no outcome and the report has no function for it, while the
  caller's outcomes after the call are still taken
  (`CallerRowsTests.AnExternCall_EndsThePath_AndTheCallersOutcomesAreStillTaken`).
- A row counts as *executed* when a `verify` entry ran, `Verified` or
  `Failed` (`TrulicCoverageTests.FailedRow_CountsAsExecuted`).
- An `Unverified` row (one whose run threw) counts on the lines and outcomes
  it reached, up to the statement it threw from, and its evidence is
  *unverified only*: the report counts it, in `hits` and in
  `condition-coverage`, a line only such rows reach carries
  `unverified="true"`, and it meets no coverage obligation
  (`TrulicCoverageTests.UnverifiedRow_CreditsTheLinesAndOutcomesItRan_AndMeetsNoObligation`,
  `TrulicCoverageTests.CoberturaReport_CountsAnUnverifiedRowInHits_AndMarksTheUnverifiedOnlyLine`). Which
  kinds the report counts and which meet an obligation are `CountsInReport`
  and `MeetsObligation` in `src/Trulic.Verification/CoveragePolicy.trulic`
  (`CoverageEvidencePolicyTests.ReportAndObligation_SplitEveryKind_AnUnverifiedRowCountsInTheReportOnly`).
  Each count names its side: a line's `ReportedOutcomes` is the report's
  figure, `ObligedOutcomes` the outcomes that meet an obligation, and a
  function's `UnmetObligations()` lists the outcomes that owe one and do not
  meet it, a crashed row's among them
  (`TrulicCoverageTests.ReportAndObligationCounts_AreSeparateMembers_ACrashCountsInTheReportOnly`).
  `ExampleOutcomes` counts the outcomes rows took and nothing else: a proved
  outcome meets the obligation and is not one of them
  (`TrulicCoverageTests.ExampleOutcomes_CountsTheRowsOnly_NotTheReportNorTheObligation`).

## What a proof covers

A proof counts, and it is labelled (#1276). Each decision outcome is credited
with the strongest evidence that establishes it, strongest first:

| Evidence | The outcome is credited when |
|---|---|
| by example | an executed verify row (`Verified` or `Failed`) took it |
| by proof only | no row took it, and Z3 finds an input in the domain of a proven `verify … forall` claim (its bindings, its `where`, their aliases' checks and the function's `check`s) whose path takes it |
| sampled only | no row took it and no proof reaches it, and a run of a sampled `forall` claim took it |
| unverified only | none of the above reaches it, and an `Unverified` row took it; the report counts it, and it meets no obligation |
| dead | Z3 proves that no legal input reaches it |

A line takes the strongest evidence of the paths that reach it. An outcome a
proven claim and a sampled claim both reach, and no row, is by proof only, and
its Cobertura line is `proven`, not `sampled`
(`TrulicCoverageTests.OutcomeAProofAndASampleReach_IsCreditedByProof_TheStrongerEvidence`).
The ranking is `EvidenceOf` in `src/Trulic.Verification/CoveragePolicy.trulic`,
whose verify rows state every combination, and coverage calls the function
generated from it
(`CoverageEvidencePolicyTests.EvidenceOf_MapsEveryCombination_StrongestFirst`).

- A proven claim credits exactly the outcomes its domain reaches. `Abs` in
  `examples/PropertyVerification.trulic` reads 2 outcomes, 1 by example and 1
  by proof only: its row takes the then side, and its claim, `where n >= 0`,
  reaches the else side and not the then side
  (`TrulicCoverageTests.ExamplesAbs_ReadsTwoOutcomes_OneByExample_AndOneByProofOnly`,
  `TrulicCoverageTests.ProvenForallClaim_CreditsTheOutcomeItsWhereReaches_ByProofOnly`,
  `OutcomeReachabilityTests.ProvenClaim_ReachesExactlyTheOutcomesItsWhereAdmits`).
  The domain holds every assumption the claim's proof makes of its inputs:
  the values its inputs' types hold (an `Integer` is a 64-bit value, a union
  value is one of its variants), its `where` with the checks of the functions
  the `where` calls, and its inputs' alias checks, on no input where their
  arithmetic overflows
  (`ReachabilityDomainParityTests.EveryInputAssumptionOfAProof_BoundsTheReachabilityDomain`
  compares the two for every claim of a corpus). It also holds what the
  language guarantees of an input that a proof need not assume: a shape or
  entity input, and each record nested in one, passed its type's `check`
  clauses when it was built. An input or field whose type is an alias over a
  record holds the record's checks too
  (`OutcomeReachabilityTests.ProvenClaim_IsNotCreditedWithABranchNoValueOfTheShapeTakes`,
  `OutcomeReachabilityTests.BranchNoValueOfANestedShapeTakes_IsDead`,
  `OutcomeReachabilityTests.ProvenClaim_IsNotCreditedWithABranchNoValueOfAnAliasOverTheShapeTakes`,
  `OutcomeReachabilityTests.ProvenClaim_IsNotCreditedWithABranchNoValueOfAFieldsAliasOverAShapeTakes`).
- Each of those types is the declaration it binds, under nominal typing: an
  input's type in the claim's module, a field's type in the module that
  declares the record, and each alias's base in the module that declares the
  alias. A name that the claim's module gives another declaration changes
  nothing. A `Box` imported without the `Bag` inside it still holds the
  library's `Bag` checks, a local `Bag` with other checks is not read in its
  place, and a local union named like a shape in another module is read as
  the union
  (`OutcomeReachabilityTests.ClaimOverARecordNestingOneThisModuleDoesNotImport_HoldsThatRecordsChecks`,
  `OutcomeReachabilityTests.FieldOfARecordAStricterLocalRecordIsNamedLike_HoldsTheLibrarysChecks_SoALiveBranchIsNotDead`,
  `OutcomeReachabilityTests.FieldOfARecordALooserLocalRecordIsNamedLike_HoldsTheLibrarysChecks_SoADeadBranchIsNotCredited`,
  `OutcomeReachabilityTests.InputOfAUnionARecordElsewhereIsNamedLike_IsCredited`,
  `OutcomeReachabilityTests.FieldOfAUnionARecordElsewhereIsNamedLike_IsCredited_AndTheRecordsDeadBranchReported`,
  `OutcomeReachabilityTests.InputOfAnAliasOverAnAliasALocalAliasIsNamedLike_HoldsTheDeclaredChainsChecks`).
  The claim's proof reads its inputs' and their fields' alias checks along
  the same bound chains, so the two sides assume the same checks
  (`AliasResolutionProofTests`), and a union payload's alias checks too
  (`AliasResolutionProofTests.ClaimOverALibraryUnionWhosePayloadsAliasALocalAliasIsNamedLike_AssumesTheLibrarysCheck_AndFails`).
  The encoder still reads a record's fields, equality and variants by its
  name in the claim's module. So a field, a union payload or a type case
  whose record type is another module's, and whose name the claim's module
  gives a declaration that does not read alike, is refused: alike means the
  same kind, the same fields in the same order with the same bound types,
  and, for an entity, the same identity
  (`AliasResolutionProofTests.ClaimOverARecordWhoseFieldsRecordALocalRecordIsNamedLike_RefusesTheRead`,
  `AliasResolutionProofTests.ClaimOverARecordWhoseFieldsEntityALocalEntityOfAnotherIdentityIsNamedLike_Refuses`).
  Some inputs' checks cannot be stated. A claim with such an input credits
  nothing at all, and a function with such a parameter reports no dead
  outcome, including in decisions that never read that input
  (`OutcomeReachabilityTests.AParameterWhoseChecksCannotBeStated_CreditsTheClaimNothing_AndReportsNothingDeadInTheFunction`;
  with a check that can be stated, the same function is credited and its
  dead outcome reported:
  `OutcomeReachabilityTests.AParameterWhoseChecksReadOnlyItsFields_LeavesTheFunctionsOtherDecisionsCredited`).
  Such an input is one of:
  - a type that does not bind;
  - a type whose alias chain ends at another module's record or union,
    whose name the claim's module gives a declaration that does not read
    alike
    (`AliasResolutionProofTests.ClaimOverAnAliasOverALibraryRecordALocalRecordIsNamedLike_ReportsNoLiveCodeDead`);
  - a name two declarations visible in the claim's module both claim;
  - a record or alias of another module whose checks read any name besides
    its own fields or `value` (a call, a constant, a variant), since such a
    name would be read in the claim's module
    (`OutcomeReachabilityTests.RecordOfAnotherModuleWhoseCheckCallsAFunction_CreditsNothing_AndReportsNothingDead`);
  - a union input whose alias chain names another union in the claim's
    module;
  - a check that does not encode;
  - a nesting deeper than three records.

  The dead-outcome rule
  asks over the same values
  (`OutcomeReachabilityTests.ProvenClaim_IsNotCreditedWithABranchNoIntegerTakes`,
  `OutcomeReachabilityTests.ClaimWhoseWhereCallsACheckedFunction_IsCreditedOnlyWithWhatTheCheckAdmits`,
  `OutcomeReachabilityTests.ClaimWhoseWhereOverflows_IsNotCreditedWithWhatOnlyTheOverflowReaches`,
  `OutcomeReachabilityTests.BranchOnlyAnOverflowingAliasCheckAdmits_IsDead`).
- A `Failed` claim credits nothing: its counterexample is a missing row
  (`TrulicCoverageTests.FailedForallClaim_CreditsNothing`). Nor does a claim
  whose domain no input passes
  (`OutcomeReachabilityTests.ClaimWhoseWhereExcludesEveryInput_ReachesNothing`).
- A sampled claim (Z3 refused it and the sampler held) credits the outcomes
  its samples ran, and nothing it did not run: the sampler's interpreter
  records each `if` side, match arm and guard leaf it takes, named as the
  emitted body's branch table names them
  (`TrulicCoverageTests.SampledForallClaim_CreditsTheOutcomeItsSamplesRan_SampledOnly_OnAColdAndAWarmBuild`,
  `TrulicCoverageTests.SampledOutcomes_AreNamedAsTheEmittedBranchTableNamesThem`,
  and for a proof `OutcomeReachabilityTests.ProvenClaim_ReachesOneSideOfAnIfExpression_NumberedAsTheEmittedTableNumbersIt`).
  A lambda the body runs is the body's code, so a decision in it counts; one
  in a callee's lambda is the callee's
  (`TrulicCoverageTests.SampledOutcomeInALambdaTheBodyRuns_IsCredited`,
  `TrulicCoverageTests.SampledOutcomeInALambdaACalleeRuns_IsNotTheBodys`).
  Only a run an assertion judged counts: what the `where` ran on a draw it
  drops, and a row a callee's check rejects partway, credit nothing
  (`TrulicCoverageTests.SampledCredit_LeavesOutWhatOnlyTheWhereFilterRan`,
  `TrulicCoverageTests.SampledCredit_LeavesOutARunACalleeCheckRejectedPartway`).
- An outcome Z3 cannot decide gets no proof credit: a decision after a
  construct the solver does not read (a `table`, for one) stays as the rows
  leave it (`OutcomeReachabilityTests.ClaimOverADecisionTheEncoderDoesNotRead_CreditsNoOutcomeOfIt`).
- The answers are stored with the claim's proof-cache entry, by each
  decision's place in the body rather than its line, so a warm build asks Z3
  nothing new and credits the same outcomes after the lines move
  (`TrulicCoverageTests.ProofCredit_IsReadBackFromTheProofCache_OnAWarmBuild`).

**Cobertura.** A line's `hits` counts the rows, the proven claims and the
sampled claims that reach it, so a tool that reads only `hits` reads no false
red. A line no row reaches carries `proven="true"` when a proof reaches it,
or `sampled="true"` when only a sample ran it, or `unverified="true"` when
only an `Unverified` row ran it; an outcome a proof or a sample
establishes counts as covered in `condition-coverage` and `branches-covered`
(`TrulicCoverageTests.CoberturaReport_CountsAProofInHits_AndMarksTheProofOnlyLine`,
`TrulicCoverageTests.CoberturaReport_CountsASampleInHits_AndMarksTheSampledOnlyLine`,
`TrulicCoverageTests.CoberturaReport_CountsAnUnverifiedRowInHits_AndMarksTheUnverifiedOnlyLine`,
`CompileCommandTests.Coverage_CountsAProofInHits_AndMarksTheProofOnlyLine`).

**Dead outcomes.** An outcome Z3 proves unreachable (an `else` the guards
before it exclude, an arm the earlier arms cover, the false side of a guard
the earlier ones imply) is dead code, and `trulic compile` reports it as
`TRULIC3022`:

```
TRULIC3022: Sign: else branch (line 14) is unreachable: the conditions on lines 9 and 12 leave no input for it. Remove it.
```

It is an error by default, and `diagnostics` in `trulic.json` can lower it
(`DeadOutcomeRuleTests.ElseTheGuardsExclude_IsReported_WithTheConditionsThatExcludeIt`,
`CompileCommandTests.DeadOutcome_FailsTheBuild_ByDefault`,
`CompileCommandTests.DeadOutcome_LoweredToAWarning_PassesTheBuild_AndLeavesTheDeadLineOutOfTheReport`).
The message names what Z3 used: the conditions on the path, the function's
`check`s, its parameters' alias checks, the `check`s of the functions it
calls before the outcome, and the rejections before it, in a callee, that did
not fire (``the condition on line 25 and the check of `Id` on line 9``,
``the condition on line 27 and the rejection in `G` on line 15``;
`DeadOutcomeRuleTests.ThenACalleesCheckExcludes_IsReported_NamingTheCalleesCheck`,
`DeadOutcomeRuleTests.ThenACalleesRejectionExcludes_IsReported_NamingTheRejection`).
Code inside a dead branch is reported once, at the branch
(`DeadOutcomeRuleTests.CodeInsideADeadBranch_IsReportedOnce_AtTheBranch`). An
outcome some input reaches, or one Z3 cannot decide, is never reported
(`DeadOutcomeRuleTests.ElseSomeInputReaches_IsNotReported`,
`DeadOutcomeRuleTests.OutcomeZ3CannotDecide_IsNotReported`). A dead outcome
is left out of `branches-valid`, and a line every path to which is dead is
left out of the report and out of `lines-valid`
(`TrulicCoverageTests.DeadOutcome_IsCountedOutOfTheTotals_AndItsLineIsDead`,
`TrulicCoverageTests.CoberturaReport_OmitsTheDeadLine_AndTheDeadOutcome`).

`trulic compile fix` removes a dead outcome only in a system that analyzes
with no error, and only where it still does after the removal. A system with
an analysis error (a name declared twice, whose callers the rule may answer
from either body) is left as written, and the editor's quick fix is not
offered there either
(`DeadOutcomeRemovalTests.ASystemThatDoesNotAnalyze_IsLeftAsWritten`,
`DeadOutcomeLiveTests.QuickFix_IsNotOffered_OnceTheModuleDeclaresTheFunctionTwice`).
A dead `else` goes, and an `if` that ends its block with
one side dead becomes its live side, so the last `else { if … }` reads as
`else`; a short `else if` link stays short when a later link is removed;
removing a dead last link without an `else` leaves an empty `else { }` in
both spellings; a dead `then` of an `if` without an `else` takes the
statement; a dead match arm goes. A removal that would add an error is left to the author,
and the diagnostic stays without a fix
(`DeadOutcomeRemovalTests`, `CompileFixCommandTests.Default_RemovesADeadOutcome_AndTheLastElseIfBecomesElse`).
A removal never changes what the function does. An outcome is dead for the
inputs that get past its condition, so the unwrap, the statement a dead
`then` takes and a dead arm with a guard, all of which drop the condition, are
made only when the condition cannot throw or reject: comparisons and Boolean
operators over names and literals. A condition that calls a function (which
can reject) or does arithmetic (which can overflow) keeps its outcome and the
diagnostic, with no fix
(`DeadOutcomeRemovalTests.DeadThenWhoseConditionCallsARejectingFunction_IsLeftAsWritten`,
`DeadOutcomeRemovalTests.DeadElseWhoseConditionCanOverflow_IsLeftAsWritten`,
`DeadOutcomeRemovalTests.DeadArmWhoseGuardCallsARejectingFunction_IsLeftAsWritten`).
A project that lowers `TRULIC3022` in `trulic.json` keeps its dead outcomes
on purpose, so neither `compile fix` nor the quick fix removes one, and
`compile fix --check` passes where `compile` does
(`DeadOutcomeRemovalTests.ADeadOutcomeTheProjectLowered_IsKept`,
`CompileFixCommandTests.Check_OnADeadOutcomeTheProjectLowered_ExitsZero_AndDoesNotWrite`,
`DeadOutcomeLiveTests.QuickFix_IsNotOffered_WhenTrulicJsonLowersTheCode`).

The editor reports the same `TRULIC3022`. Each function with a body has a
dead-outcome entry that the live verification lane asks Z3 about, with the
same cost and cancellation as a `forall` claim, so a function with only
`verify` rows is asked too. The entry draws no obligation, and its finding is
the one `trulic compile` reports
(`IncrementalDriverTests.ExecuteEntries_OnADeadOutcomeEntry_ReportsWhatTrulicCompileReports`,
`DeadOutcomeLiveTests.DeadElse_ReachesTheMergedPublishWire_AsTrulicCompileReportsIt`).
An edit that makes the outcome live clears it
(`DeadOutcomeLiveTests.AnEditThatMakesTheElseLive_ClearsTheFinding`). The
quick fix on the diagnostic makes the same removal as `trulic compile fix`
(`DeadOutcomeLiveTests.QuickFix_RemovesTheDeadElse_AsCompileFixDoes`,
`DeadOutcomeRemovalTests.Plan_LiftsAMultiLineLiveSide_ToTheIndentOfTheIf_AsTheEditorWritesIt`).
It is not offered once the function has changed since Z3 answered
(`DeadOutcomeLiveTests.QuickFix_IsNotOffered_OnceTheFunctionChangedSinceZ3Answered`).
An enclosing branch passes the chain's continuation outward only when its sibling exits; this applies at every nesting depth
(`TrulicCoverageTests.CodeAfterChain_ExitingSiblingBranchesCarryDeadEvidence`).
A terminal condition that can fail instead reports its unreachable false outcome without a fade range; its evaluation must remain
(`DeadOutcomeRuleTests.TerminalFallibleCondition_HasNoDeadSpan`, `DeadOutcomeLiveTests.TerminalFallibleCondition_IsNotUnnecessary`).
The editor fades the dead code: the diagnostic spans the whole outcome (the
branch body, the match arm, the guard condition, or the code after an `if` to
the end of its block; a terminal chain without dead following statements
names its redundant condition instead) and is tagged `Unnecessary`, at the severity
`trulic.json` gives the code; a code set to `"none"` shows nothing
(`DeadOutcomeRuleTests.CodeAfterChain_AnchorsAtTheFirstDeadStatement`,
`DeadOutcomeRuleTests.CodeAfterChain_AtTheEndOfAThenBlockNamesTheRedundantCondition`,
`TrulicCoverageTests.CodeAfterChain_HasTheSameDeadEvidenceAsTheDiagnostic`,
`DeadOutcomeRuleTests.AFindingSpansTheWholeDeadOutcome_ForEachKindOfOutcome`,
`DeadOutcomeLiveTests.DeadElse_IsGreyedOverTheWholeElseBody_AtTheConfiguredSeverity`).

**The mix.** The engine counts each function's outcomes per evidence kind
(`FunctionCoverage.Mix`) and sums them per module
(`TrulicCoverage.MixByModule`); no percentage is derived from it. The docs
page, `docs.json` and the trust report show it from #1280.

## What the build requires

The report counts evidence; the build requires that every outcome be taken.
An outcome no `Verified` row, proven claim or sample takes is `TRULIC3005`,
named at its line as it is written
(`OutcomeObligationTests.EachKindOfOutcome_IsNamedAsWritten`). The report and
the obligation read the same records with one difference: a `Failed` row
counts in the report and meets no obligation
(`OutcomeObligationTests.AFailedRow_IsCreditedByTheReport_AndNotByTheObligation`).
A dead outcome (`TRULIC3022`) is out of both
(`OutcomeObligationTests.ADeadOutcome_OwesNoRow`). A helper's outcome that
some input reaches and no caller's row takes stays owed, by a row of its
own (`CallerRowsTests.AnOutcomeNoCallerTakes_StaysOwed`). Former caller context is advisory; see [the diagnostic history contract](language-reference.md#caller-diagnostic-history).

The editor judges a function only once the rows of every function that
calls it ran against the text the workspace holds, since any of them can
take its outcomes. A caller's rows run when its file is open, and their
answer is kept when its tab closes, while the workspace text is the text
they ran; an edit of a caller's row re-judges the callee's open file
(`CallerRowGatingTests.AnOpenCaller_Credits_AClosedOneKeepsItsReport_AndAStaleOneRunsAgain`,
`CallerRowGatingTests.AnEditOfTheCallersRow_RefreshesTheCalleesFile`).
Once a closed caller's text, or what it calls, changes, its rows run again
over the workspace text, once per text, off the editor's path, and the
callee is judged with them
(`CallerRowGatingTests.AnEditOfTheCallee_AfterTheCallerClosed_RunsTheCallersRowsAgain`).
A `transitions` block's rows count as a caller's: they credit the helpers
its guards and updates call, as in `trulic compile`
(`CallerRowGatingTests.ATransitionsRow_CreditsTheHelperItsGuardCalls`).
Rows run again when a helper they call from their inputs or expected side
changes, though the function they test did not
(`IncrementalDriverTests.ADeadOutcomeEntry_ChangesWithAHelperItsRowsCall`).
That is the limit of the editor's view: a function with a caller whose
file has not been opened this session shows no `TRULIC3005` until that
file is opened, and `trulic compile` is the judge in the meantime. The rows Z3 names are asked
once per text (`CallerRowGatingTests.ThePublishesOverTheSameText_AskZ3ForTheRowsOnce`).

A `TRULIC3005` names the row that would take it when Z3 finds inputs a row
can write (the limit is below). Z3 is asked for inputs that reach the
outcome with no `+`, `-` or `*` overflowing on the way, small ones (within
±1000) first, and the message names the row they make, with `___` as its
expected value:

```
Sign: then branch of `if (n < 0)` (line 8) is reached by no verify row. The inputs (n = -1000) reach it: `trulic compile fix` adds the row `(-1000) == ___`, and the expected value is yours to state
```

(`RowSuggestionTests.AnUntakenOutcome_NamesTheRowZ3sInputsMake_WithABlankExpectedValue`).
`trulic compile fix` and the editor's quick fix add that row to the
function's first verify block
(`CompileFixCommandTests.Default_AddsTheSuggestedRow_WhoseBlankKeepsTheBuildRed`,
`SuggestedRowQuickFixTests.QuickFix_AddsTheRowTheMessageNames_AsCompileFixDoes`).
`compile fix` adds none while the build rejects the program for another
reason, at the severities `trulic.json` gives: an error the project lowers
does not stop the row
(`RowSuggestionTests.Rewrite_AddsTheRow_WhenTheOtherErrorIsOneTrulicJsonLowers`),
and a warning it raises to an error does
(`RowSuggestionTests.Rewrite_AddsNoRow_WhenTrulicJsonRaisesAWarningToAnError`).
`compile fix --check` runs no row, so it neither adds nor asks for one:
`trulic compile` reports the untaken outcome as TRULIC3005 and names the
row, so CI, which runs `compile fix --check` and then `compile`, runs the
rows once
(`CompileFixCommandTests.Default_AddsTheSuggestedRow_WhoseBlankKeepsTheBuildRed`).
The expected value is never read from the code: `___` is `TRULIC2002` until
the author states it, so the build stays red.

A row writes each input as a literal: a number or a `Boolean` as Z3 gives
it, a union input as the payload-free variant Z3's model picks
(`(Light.Green) == ___`,
`RowSuggestionTests.AUnionInput_IsWrittenAsTheVariantThatReachesTheOutcome`),
and a `String` input the decision reads only by equality with other String
inputs, or not at all, as letters that keep the model's equalities
(`RowSuggestionTests.AParameterTheDecisionDoesNotRead_IsWrittenAsAnyValueOfItsType`,
`RowSuggestionTests.StringInputsComparedWithEachOther_AreWrittenAsLettersThatKeepTheirEquality`).
When there is no such row, the message says so and suggests none.

**The limit, measured.** Over the root system (34 files, 92 functions with
decisions, 513 outcomes Z3 does not prove dead), asking `RowSuggestion.Rows`
for a row for every outcome as if no row took it, 188 outcomes get one: 40
functions get a row for every outcome, and 41 for none (#1292, measured
when this rule shipped). What blocks the other 325, the encoder's stops
sorted by what the body holds:

| Cause | Functions | Outcomes |
|---|---|---|
| The encoder stops in the body before the outcome, and the body holds a `String` literal, which the encoder refuses (ADR-0028) | 39 | 278 |
| The same, at a `table` with no `String` literal | 4 | 21 |
| The same, at another form | 4 | 13 |
| A call to a function whose body the module cannot see | 1 | 6 |
| The reaching input is a union variant with a payload | 4 | 5 |
| The function takes a capability | 1 | 2 |

The functions with a `String` literal include 7 with a `table` too, and
one function is listed under two causes. So in a typical policy module,
which matches on `String` names, `TRULIC3005` suggests no row
(`RowSuggestionTests.WhenZ3FindsNoInputARowCanWrite_NoRowIsSuggested_AndTheMessageSaysSo`,
`RowSuggestionTests.ABodyTheEncoderDoesNotModel_GetsNoRow_AndTheMessageSaysSo`,
`RowSuggestionTests.AStringInputTheDecisionReadsOtherwiseThanByEquality_GetsNoRow`).
An outcome every reaching input overflows on the way to gets no row either
(`RowSuggestionTests.InputsThatOverflowBeforeTheOutcome_AreNotSuggested`).
Encoding a `String` literal as a value of its own is the change that would
reach most of them.

`if` conditions record each `&&`/`||` leaf as a false/true pair in a sibling
condition site. Short-circuited leaves record nothing;
`TrulicCoverageTests.IfCondition_RecordsEveryEvaluatedLeaf` pins both forms.

Commands and fact groups follow the [outcome-owner rule](language-reference.md#outcome-owners-and-entry-domains). `TransitionOutcomeReachabilityTests.CheckEntryDomain_ComesFromActualInputsAndEarlierDecisions` checks their dead-outcome domains across aliases, valid records, guards and earlier checks. `TrulicCoverageTests.TransitionArrows_WithSameTarget_RemainDistinctOutcomes` checks arrows with the same target. `TrulicCoverageTests.TransitionProof_CreditsOnlyItsWhereDomain` checks restricted proof credit. `TrulicCoverageTests.FactGroup_ReportsEveryArm_AndProjectIdsStayUnique` checks fact arms and project emission IDs.

## Feeding an existing coverage pipeline

The report merges with ordinary .NET coverage artifacts:

```bash
reportgenerator -reports:"coverage/*.xml" -targetdir:coverage-merged -reporttypes:Cobertura
```

The merged report is `coverage-merged/Cobertura.xml`, and its `<coverage>`
element carries the totals a gate reads: `line-rate`, `branch-rate`,
`lines-covered`, `lines-valid`, `branches-covered` and `branches-valid`.

Codecov, Coveralls, GitLab, and Azure DevOps ingest the file as-is; the
`.trulic` files appear next to your C# sources in the merged report. This
repository's own CI does not merge it: the build gates the `.trulic`
sources through `TRULIC3005`, so the `trulic` job uploads the report as the
`trulic-source-coverage` artifact and the C# gate's totals count only the C#
suites (`.github/workflows/dotnet-tests.yml`,
`WorkflowCoverageMergeTests.TheTrulicSourceReport_IsUploaded_AndLeftOutOfTheMerge`).
The `suites` lane runs its complete test projects. The `e2e` shards together
run the complete E2E project, and
`WorkflowCoverageMergeTests.E2EShards_AreDisjointAndComplete` checks that each
E2E test runs in exactly one shard. Each E2E shard restores and builds the full
solution so `DocCommentOwnershipTests.EveryDocumentedMember_HasExactlyOneSummary`
reads every project's generated documentation. The `suites` lane builds its
project closures.
`WorkflowCoverageMergeTests.CoverageInputs_RequireEveryProducerReportAndRejectExtras`
checks that the merge requires every C# report from these lanes, each E2E shard
and each verification shard.

### Do not merge with `dotnet-coverage merge`

`dotnet-coverage merge` gives a different branch total for the same reports.
It unions conflicting per-line `<conditions>` sets in an order it does not
fix, so the count of condition records moves between runs and the branch
population moves with it. The line total holds, so the non-determinism is
visible only in the branch figure. [#925](https://github.com/trulic/trulic/issues/925)
records the measurement: repeated merges of one set of reports, and a commit
this repository's CI failed and then passed on a re-run.

The upstream issue
[microsoft/codecoverage#104](https://github.com/microsoft/codecoverage/issues/104)
is open: the Cobertura writer omits the condition records for a line whose
branches are all covered, so two reports of one line disagree about whether it
carries any. 18.11.0, the latest release, still does this. Merging through the
native `.coverage` format is not a way round it: that format carries no branch
data, so the branch gate would pass at `branch-rate="1"` on any code.

ReportGenerator keeps every condition record instead of merging the
conflicting sets away, so both populations are larger and both rates are lower
for the same code. **No coverage figure from one tool compares with a figure
from the other, for branches or for lines.** The `test` job of
`.github/workflows/dotnet-tests.yml` carries the measurement each threshold
comes from, beside the threshold, and
`WorkflowCoverageMergeTests.EveryThreshold_RecordsTheDerivationItComesFrom`
holds the two together. The job pins the ReportGenerator version, merges
twice, and fails when the two answers differ or when either is incomplete.

## Generated C# is excluded from IL coverage

Every type the Trulic compiler emits carries
`[ExcludeFromCodeCoverage]`, so dotnet-coverage / coverlet / VS coverage
leave generated code out of your line/branch denominators. Boundary
parsers, verification manifests, and facade overloads your host never calls
would otherwise silently sink an adopter's coverage gate — the logic's
coverage is measured where it is written, in the `.trulic` source, by the
verification obligations and this report.
