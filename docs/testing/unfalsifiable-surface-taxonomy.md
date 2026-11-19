# Unfalsifiable-surface taxonomy

**A surface that reads as verification and cannot report a failure.** AGENTS.md
§ Testing guidelines states the rule and the question to ask of any harness,
gate, audit table or paragraph, and is the one place either is written (#864).
This file records what was decided about each way that answer comes back no.

There are six axes. Each carries a decision — a **mechanism**, an **audit
table**, or an **accepted limit** with the reason — and the place that decision
lives. A further instance belongs in one of those places, and
`UnfalsifiableSurfaceTaxonomyTests` holds that: every document under
`docs/testing/`, at any depth, is the home of exactly one axis here, so a new
file arriving beside them fails until an axis claims it.

## The axes

| Axis | The surface cannot fail because | Decision | Home |
|---|---|---|---|
| **Pins nothing** | the assertion names one fragment and leaves every other character free | accepted limit | [output-validation-inventory.md](output-validation-inventory.md) |
| **Wrong altitude** | the harness builds a shape production never reaches, so the assertion holds of nothing a user meets | audit table | [harness-altitude-audit.md](harness-altitude-audit.md) |
| **Cannot generate the input** | the sweep derives its inputs from the implementation, so it certifies that implementation's blind spots instead of probing them | audit table | [mutation-blind-spot-map.md](mutation-blind-spot-map.md) |
| **No executable counterpart** | the claim is prose, and no edit to the code can make prose fail | mechanism | `ProseSeverityClaimTests` |
| **Never executed** | the assertions exist, compile, and nothing runs them | mechanism | `DocsSnippetsCompilationTests` |
| **Different producer** | the test uses a different build SDK or runtime from the behavior it claims to validate | accepted limit | [numeric-runtime-upgrade.md](numeric-runtime-upgrade.md) |

### Different producer

An older target framework does not identify the SDK that folds its constants or
the runtime that executes its numeric conversions. The numeric upgrade gate
records both producers and runs their matrix without changing the target first.
Unavailable runtime cells remain unexecuted; passing another cell supplies no
evidence for them. `RationalTests` checks the requested runtime identity, and
`NumericPlatformConversionTests` rejects affected conversion routes in emitted
code. Hand-written host conversions retain a separate supplied-value audit.

A project path does not choose the SDK that builds it; `dotnet` reads
`global.json` from its working directory. A CI telemetry test ran the summary
script from a temporary directory, so the runner's newer SDK built the
telemetry tool and failed. `.github/ci/test-summary.ps1` now runs the actual
`summarize.sh` beneath a caller `global.json` that requests an SDK no host can
resolve, and requires real `dotnet --version` there to show the host's refusal.
Either command leaving the repository then fails the whole-output check, even
on a host with one SDK. A malformed `global.json` poisons nothing by itself:
the host ignores it and picks the newest SDK; the SDK 10 CLI fails to parse
it; the SDK 11 CLI does not. On a runner that also had SDK 11 the control went red while
both commands stayed in the repository. `test-summary-cap.sh`
checks the fallback with a `dotnet` that fails. Neither shows that another SDK
builds the tool; only the CI runner supplies that evidence.

### Pins nothing

A solver outcome alone does not establish a reachable defect. `DecimalConversionProofTests` pins the exact unknown-definedness refusal and the complete, consistently rendered conversion witness that the interpreter confirms, with controls for corrupt reason, witness and replay data.

A successful read does not certify a later generation-bound read. `CallerRowGatingTests.PartialCallbacks_FinalSnapshotsRetryGenerationRejection` gates both final reads across both close states; `CallerRowGatingTests.PartialCallbacks_FinalCalleeWaitRejectsMissingOrChangedPopulation` keeps missing and incorrect whole populations red under the existing deadline.

A poll must assert the snapshot that satisfied its predicate. Re-evaluating a generation-bound query can replace that snapshot with a correctly rejected stale read. `CallerRowGatingTests.PartialCallbacks_AcceptedSentinelSnapshotSurvivesAStaleRecheck` crosses callee close state with a report admission at the commit seam and retains the whole diagnostic populations.

A drain test that cancels only during Dispose cannot detect prior cancellation dropping unfinished resource users. `SchedulerCancelledDrainTests.RemovalCancellation_DoesNotEndExecutionOwnership` demonstrates that ordering; `SchedulerCancelledDrainTests.PriorCancellation_KeepsAllResourceUsersDrainable` crosses cancellation route, resource ownership and waiting API. Queued-worker and empty-shutdown controls bound the adjacent states. The natural editor timeout causes remain separate, unproven claims.

A drain test that only checks that Dispose returns cannot catch a missing cancel. `VerificationScheduler.Dispose` stops waiting after its own 5-second drain bound and returns either way. `VerificationSchedulerConcurrencyTests.Dispose_DrainsInFlightDischarge_WithoutThrowing` also asserts that the held discharge saw its cancellation.

A literal console prefix can hide a diagnostic behind SGR presentation. `CallerProvenanceTests.Messages_PresentationGrid` crosses color, wrapping and complete changed/missing/extra populations; `CallerProvenanceTests.Messages_ActualProcessPresentation` checks both explicit subprocess modes. Non-SGR content remains significant.

Caller refresh alone does not assert former-row wording. `CallerRowGatingTests.AnEditOfTheCallersRow_RefreshesTheCalleesFile` pins both complete populations and the former identity; `CallerProvenanceTests.SeparateProcesses_RetainFormerRows_AndFixOnlyTheCallee` crosses process lifetime and the insertion destination.

A non-null query sink alone does not establish a proof report or its cache isolation. `CallerProvenanceTests.ProofReport_PreservesLatestHistoryAcrossProcesses` checks real proof artifacts across CLI processes; `RunnerHistoryRootTests.OnlyExplicitRootPersistsHistory_QuerySinkBypassesOnlyProofCache` crosses root and history policies with a poisoned proof entry and rechecks each captured SMT query.

Declaration totals do not pin executable-owner identity or a claim reference's
recorded host. `DocEvidenceIdentityTests` crosses checked declarations with
same-named functions, transition owners and original claim records.
`EvidencePersistenceTests.PersistedCheckedAliasAndSameNamedFunction_RetainDistinctWholeEvidence`
checks exact owner counts, complete lists and rendered evidence after unchanged
builds. Equal edits on colliding names prevent spelling-based attribution.

Private caller examples need a zero-outcome fixture: outcome-credit tests cannot
observe their absence. `CallerRowsTests` pins exact quotes and crosses subject,
identity, exit, verification state and own rows.
`ObligationCodeLensProviderTests` exercises the live handler after measured
reports arrive and after a newer workspace edit makes those reports stale.
`PrivateRejectionEvidenceTests.ModuleAnalysisReads_DoNotScaleWithTheNumberOfPrivateRejecters`
counts analysis input reads for one and twelve helpers; it does not measure
other work or wall-clock performance.

CI selection can omit readers of shared inputs while each selected test passes.
`CiChangeSelectionTests.DocumentationSelection_CoversMarkdownAndTestingDocumentsReaders`
checks direct Markdown readers and callers of `TestingDocuments` or `TypingCorpus`
against the documentation filter. Its class summary states the limits of that scan.
`CiChangeSelectionTests.DocumentationSelection_CoversTheCliProofChangelogReader`
pins the CLI check that reads the proof result changelog.
`CiChangeSelectionTests.DocumentationSelection_CoversGrammarKeywordDrift`
pins the grammar keyword check in the focused lane.

A scan of built solution outputs can pass over fewer projects after a scoped build.
`WorkflowCoverageMergeTests.SuiteLanes_RunCompleteProjectsWithOriginalCoverage`
pins the full E2E solution build so `DocCommentOwnershipTests` retains its population
on the same runner.

A coverage merge can pass thresholds over an incomplete set of downloaded reports.
`WorkflowCoverageMergeTests.CoverageInputs_RequireEveryProducerReportAndRejectExtras`
derives the required files from all coverage uploads and runs the input check
with each file missing, an extra file, and empty reports.

Line-ending normalization can hide platform-dependent output in a whole-string
comparison. `MermaidEmitterTests` compares diagrams directly, and
`LifecycleAcceptanceTests` rejects carriage returns in the composed page.

`WorkflowMutationHonestyTests.AggregateCommand_MatchesAdapterWithSummaryAppendAndRefusal`
compares unmodified process output and file bytes. Contract fixtures change
only expected platform line endings; actual output remains untouched.


The decision is an **accepted limit**, and the audit is the acceptance. What a
new output surface must do instead of a substring assertion is the whole-output
rule in AGENTS.md § Testing guidelines; the inventory is the classification of
every surface against it. The population is bounded as far as a name settles it
— every producer the shipped source declares as an `Emitter` or an `Exporter`
must be listed or covered by a listed one — and no further, because "output
surface" has no owner to ask. What no gate re-takes is the row's own claim: that
its stated strategy is the strategy its named test uses. The inventory's
§ "What holds this file" states both halves.

Whole-number constant classification can drift while compiler tests still
accept the emitted text. `WholeNumberConstantsTests` asserts exact folded
values and distinguishes all-constant branches from mixed branches.
Likewise, successful generated code does not pin the binder's result metadata.
`ResultFlowTests` checks container order, depth below the outermost branch,
and callback selection; `ResultFlowE2ETests` checks executed values and the
complete nested-type disagreement diagnostic.

The runtime `PublicAPI` baseline has a narrower accepted limit: its analyzer
format records generic parameters but omits their constraints. A constraint
can therefore disappear while the baseline stays green. The binary reflection
test `RuntimeAbiTests.TrulicSortBy_KeyParameterRequiresSelfComparable` pins the
constraint that makes an emitted one-argument `sort` call host-type-safe.
`RuntimeAbiTests.TrulicText_OfEnum_RequiresAValueTypeEnum` pins the typed text
helper's complete enum constraints and rejects a non-enum instantiation.

Benchmark smoke execution can succeed while a fixture performs less work.
[MutationSweepBenchmarks.Setup](../../src/Trulic.Benchmarks/MutationSweepBenchmarks.cs)
pins the complete variant population, outcomes, executed rows, and counters;
counterfactual reports must fail its guard.
[SourceGeneratorBenchmarks.Setup](../../src/Trulic.Benchmarks/SourceGeneratorBenchmarks.cs)
pins generated files and runs independent function-result checks, including a
body edit whose boundary result must change. The benchmark smoke gate executes
these checks; it does not enforce latency thresholds.
[VerificationRuntimeBenchmarks.Setup](../../src/Trulic.Benchmarks/VerificationRuntimeBenchmarks.cs)
pins verify-row identities and every outcome state, including loaded phase execution.
Counterfactual runs must fail its guard; the compile phase must reject invalid emitted C#.

A parity test that asserts only `Verified` cannot distinguish a proof from a
sample, or show that reordered labels still bind the intended inputs.
`VerifyRowLabelTierParityTests` now asserts proof evidence, sample counts and
refusal reasons. Its sampler grid includes a wrong positional twin that must
fail, so the fixture can expose a binding swap.

A counter test with only two snapshots cannot expose a reset that recovers before
the final sample. CI telemetry uses three-sample reset/recovery, gap and scope-return
fixtures in `.github/ci/test-resource-summary.ps1`. The whole output contract in
`test-summary.ps1` checks resource, allocation and post-pruning results; nonempty
summaries alone do not establish those properties.

### Wrong altitude

Scheduler cancellation tests do not protect history writes by diagnostic readers. `CallerRowGatingTests.OlderDiagnostic_CannotReplaceTheLatestVerifiedCaller` gates an older diagnostic computation while newer reports arrive; `CallerContextTests.SharedWording_DoesNotReplaceAdmittedCallerContext` checks the shared wording reader separately.

`RationalEncodingControlTests` exercises proposed arithmetic directly in Z3;
`ExactRationalRegressionTests` exercises a test-only host implementation. Neither
establishes that Trulic parses, infers, emits or verifies Rational programs, or
that its mutation pipeline handles them. The [prototype report](../research/exact-rational-arithmetic-2026-11-05.md)
keeps those integration claims outside the experiment's evidence.

`RationalProductionTests.RefinedMatch_ComponentCoverageRetainsDomainForAnalysisRejectedGuards`
asserts the analysis errors before exercising the verification component. Its
guarded-only match cannot establish coverage for an admitted Trulic program.

A lexeme-only grammar invariant cannot distinguish a built-in type from a variant declared with the same spelling. The extension's declaration-role controls cross union/error/enum heads with payload and signature type uses; a role marker alone does not prove that the grammar assigned the right role. See `grammarInvariants.test.ts` and `grammarScopes.test.ts`.

An absence assertion over a retired diagnostic producer cannot establish fact identity. `TransitionOutcomeReachabilityTests.FactIdentity_UsesTheExecutedVariant` executes shadowed, resolved and qualified fact heads and checks both taken and missing outcomes.

A static per-target transition tally cannot establish per-arrow execution. `TrulicCoverageTests.TransitionArrows_WithSameTarget_RemainDistinctOutcomes` observes emitted sites and executed outcomes instead.

A hand-built replay result that already carries a resource reason cannot show
that a run keeps the reason. `ClaimCrossCheckTests.ResourceLoss_NeverConfirmsAReplay`
pins only the mapping after it; `AnExceptionInsideTheRun_KeepsItsKindInTheReplay`
and `AnAllocationFailureInsideTheRun_IsAResourceLoss_AndIsNotCached` raise the
exception inside a judged row through the sampler's judged-row test seam.
A wrapper on the parsed AST does not reach the dispatcher's run, because its
lowering rebuilds the body; each such test asserts its injection count.

A worker-start deadline measures scheduling before cancellation occurs.
`DeadOutcomeRuleTests.ACancelledRun_StopsTheQueryItHasInFlight` cancels at worker
acquisition and measures completion from that boundary. A missing execution
cancellation scope must still make the test fail.

A closed literal row cannot establish which value names a verify row admits.
`UndefinedReferenceAnalyzerTests.ClosedVerifyRows_StaySilent` is only a silence
control; `ClosedRoots_DoNotInheritUnrelatedValueBindings` crosses the selected
lowered roots with names bound elsewhere and pins complete refusals and locations.

The decision is an **audit table**, and its population is derived rather than
listed: every class in `Trulic.Verification.Tests` that references a module
entry point of the parser facade has a row whose census is re-taken, with the
facade asked for the entry points and the syntax tree for the references. An audit whose membership is hand-kept cannot report
that its population moved, which is the defect it exists to record wearing the
audit's own clothes; what the derivation reaches and what stays judgement are
in the audit's § "What holds this file".

The home carries a SECOND table that this description does not cover: defects
that landed outside the derived population, in the projects the audit declines
to census and in a surface with no C# classes at all. It is hand-kept end to
end — no gate reads it, and nothing re-takes its counts — which is the exposure
this axis names, taken deliberately there because a derived population spanning
all test projects and a TypeScript entry point is a larger mechanism than the
finding justifies. The audit's § "What holds this file" carries that reasoning;
this row describes the derived half only.

### Cannot generate the input

An owner-derived CC fixture population cannot detect a missing owner or root.
`ComplexityOwnerGridTests` bounds declarations and boundary properties independently,
pins source-derived locations and counts, and detects owner/root omission mutants.
A numeric parity grid after decimal rounding cannot distinguish a fractional token
from the integer it rounds to. `ComplexityConfigTests.MaximumUsesExactDecimalToken`
asserts the original tokens against explicit bounded integral results.

Real filesystem probes of malformed UNC paths can stall before an assertion runs. `SourceFileLocatorTests.InvalidPathCharacters_DoNotReachTheFilesystemProbe` crosses path prefixes, invalid characters and live controls with an injected probe; the real-file cases retain filename fallback.

An unconditional delegated entry cannot expose a missing success-domain dependency. `TransitionOutcomeReachabilityTests.InheritedEntryDomain_UsesDelegatedSuccessBeforeOwnChecks` crosses source, guard and rejection gates with live controls, nested checks, local/imported unions and record kinds.

The run that checks a proven claim samples at random, and a random input almost
never lands on a rounding tie, so a wrong tie rule in the encoder proves a false
claim and the samples agree. `RoundingTieGridTests` closes each claim's domain at
the decision point, so Z3 must answer there and the run replays that input.

A declaration population derived only from switch labels misses modifiers
consumed before dispatch. `vscode-extension/test/compilerFacts.test.ts` checks
a prefix independently of the switch; the grammar recovery gate uses both.


A source-spelled visibility toggle can also move node locations, so the location
fingerprint can hide a missing visibility dependency. `MutationRatchetTests.VisibilityToggle_InvalidatesMeasurementsWithoutChangingExecutableHash`
changes only the AST visibility and keeps every location fixed.


Direct literals cannot expose redaction gaps under printable wrappers.
`DocSurfacingAndRedactionTests` and `CallerRowsTests` pin composite rows and their caller quotes.
The redacting-field census derives its population from field-bearing AST types, including metadata and rejection fields.
A verify block on a dedicated line cannot expose deletion of a shared header or body;
`SuggestedRowQuickFixTests` covers shared lines and out-of-span trivia.
`OutcomeObligationTests.AnOwnFunctionInput_SelectsTheOuterCall_AsTheSubject` distinguishes a nested input call from the row's outer subject.

Fast real-driver runs do not deterministically exercise reversed completion order.
`ClosedRerunTests` gates injected drivers to hold the older closed-target refresh until the newer refresh finishes.
`CallerRowGatingTests.AnEditOfTheCallee_AfterTheCallerClosed_RunsTheCallersRowsAgain` normalizes fixture newlines before its asserted source edit.

A case-insensitive filesystem cannot create sibling folders whose names differ
only by case. `ModuleNamesFolderModeTests.FolderMode_SiblingFolderCollisions_FollowTheFilesystem`
checks whether the fixture creates distinct folders and also covers hyphen versus
underscore collisions. `ModuleIdentityTests.Folders_SiblingsDifferingByCaseOnly_ReportTRULIC2073`
checks the case-collision rule with explicit paths on every host.

Text edits can leave a fixture unchanged when its newline convention differs
from the edit pattern. `WorkflowYaml.Fixture` normalizes workflow fixtures before
edits; `WorkflowCrashDumpTests.FixtureEdits_RemoveTheCreateStep_WithEitherLineEnding`
checks both newline conventions against the gate's exact refusal.

`TransitionDecorationTests.FixtureEdit_RemovesExactlyTheRequiredRow` checks the
required removal with LF and CRLF; `FixtureEdit_RefusesMissingOrRepeatedTargets`
rejects a missing or repeated target. `TransitionHandlesTests.FactGroupPositions_KeepTheCompletePopulation_WithEitherNewline`
and `TransitionExpressionLspTests.FixtureBlock_StopsAtItsOwnBrace_WithEitherNewline`
pin complete line/group boundaries so a carriage return cannot extend the expected
reference population into a later declaration.

`DocArtifactGoldenTests` compares the emitted HTML without newline normalization.
`DocumentationHtmlEmitterTests.EmbeddedAssets_UseLf_AndPreserveTheSuppliedMermaidBytes`
separates stable embedded asset bytes from the supplied script's newline convention.

`TransitionHandlesExecutionTests.AFieldMachineWithAStateSeed_HasNoReplay`
exercises LF and CRLF fixtures so its source edit cannot depend on checkout
line endings.

A probe classification can also absorb a regression when the expected manifest
changes with the implementation. The four #795 weekday collision probes became
rejected when a legal temporal member was refused, so the corpus stayed green.
`MemberSurfaceE2ETests.DateDayOfWeek_WithDeclarationNameCollision_AnalyzesAndEmits`
independently requires silence and emitted-code compilation across the local or
imported tag or trait axes.

A rejected probe does not pin the code its legal form emits.
`SubjectApplicationEmissionPhaseE2ETests` retains a closed rejecting-subject
fixture with Boolean constant patterns, compiles it and runs success and
rejection rows.

A framework-output scan can absorb the same implementation blind spot when it
derives detectable names from the framework-name owner or exempts a spelling by
value. `FrameworkEmissionQualificationTests` instead derives 1,335 public type
names from a pinned framework-assembly population and takes an exact file,
member, name, and count census of every non-output occurrence. Its mutations
add a bare type and a second occurrence of an existing source-only spelling.

A name projection can erase an owner's distinctions before a membership check
reads them. `OwnerReadingTests.NestedTypes_KeepTheirDeclaringTypeIdentity` crosses
direct type and type-keyed pair carriers with same-named nested types under
different declaring types. The reader preserves their complete declaring paths.

A lock-step equality between two walks passes when both walks skip the same
subtree. `BranchSitesTests.Site_Count_Aligns_With_CyclomaticComplexity` held while
neither walk entered a lambda body (#659). It now also pins the exact cyclomatic
complexity of a lambda
fixture, so one side of the comparison has an independent source, and
`LambdaBodyBranchCountTests` compares each lambda fixture with its twin outside
the lambda.

Two answers, because the axis has two shapes and only one of them has an owner
to ask.

Where the input space belongs to somebody else, the answer is a **mechanism**
that refuses what it has not proven it reads. `WorkflowCrashDumps.RecognizedKeys`
is the shape: a `FrozenDictionary` of the workflow keys the crash-dump gate
handles, and every key outside it is refused by name rather than ignored, with
arrival checked against a vendored schema copy bounded by a digest, a key pin
and an age bound (#846). The residual is bounded and stated on `WorkflowSchema`
rather than implied — the copy is not GitHub's, and no refresh makes it so.

That mechanism refuses keys, and a key was not the only way in. Which jobs the
gate judges is taken from a walk of the job's own node graph rather than from
the step keys the reader knows, and a `run:` value is matched as written AND
with every reference the file spells substituted in — a matrix cell, an `env:`
value, a literal assignment the script already made. The two are a union, so
substitution can only add a command and never rewrite one away, which is the
answer to a defect that arrived twice: a widening that narrowed. A `dotnet test`
nested inside a step, or carried in behind `${{ matrix.cmd }}`, `$SUITE` or
`${FLAG:+…}`, is therefore read or refused by name (#847), and the claim is
about a `run:` value rather than about every way a job can run a command.

What stays outside is not summarised, and that is the decision rather than an
omission. Two summaries were tried and neither discriminated: "the command text
is not in this file" is a property the refused class shares, and "who supplies
the value" does not separate a shell-produced name from one a later step writes.
`WorkflowCrashDumps.RecognizedCarriers` holds it as one entry per carrier arm
and supplier instead, each saying what the gate does and why — the fifth
population this gate has, and the one every carrier defect landed in while the
other four, each pinned, were quiet. All three of its sides are derived: the
arms from the reader's own patterns, the suppliers from the type that declares
them, and what each pairing does from running the reader on a fixture that
reaches it. The spellings each arm admits are derived too, from the operator
sets the patterns are built out of, because a fixture that spells an arm one
way witnesses one operator while the arm admits a dozen — which is how a pattern
replacement sat in the set whose rule says the operator cannot add text.

The step's `uses:` is the case with no owner to ask: an action writes
`GITHUB_ENV` from code this repository does not hold, and refusing every action
step would refuse every committed workflow, so the gate carries an account of
the references a job may run before its last test step and reports any other as
unaccounted-for. That account is the weakest claim either half makes, because no
gate re-takes it — it was read once from each action's shipped bundle — and
`WorkflowCrashDumps.AccountedActions` says so where a reader meets it, along
with the three bounds a reader would otherwise assume away.

Where the input space is a catalog this repository owns, no such refusal
exists: a mutation operator cannot derive an edit for a fault class it has no
operator for, and there is nothing to ask but judgement. That answer is an
**audit table**, and the blind-spot map carries it with a gate under its
measured half and its judgement half saying so.

The same answer applies to a second catalog this repository owns: which of its
own test classes make a completeness claim, and where each claim's population
comes from. A check recognises the claim and cannot decide its provenance, so
that decision is judgement and the answer is again an audit table.
`GateProvenanceAuditTests` holds that table's population against the test
classes the built assembly declares, in both directions, and asserts the set of
classes whose claim nothing answers, so that set falls only by a stated edit.
A row that grades a class against an owner names that owner as a REFERENCE
rather than in prose, and the gate resolves it and crosses every member of an
owner that is a set of names against what the row covers or declines: the
criterion this table applies to other classes, executed against its own rows.
What is left to judgement, and what a wrong row looks like, is stated beside the
states.

A third shape has no missing input at all. The oracle's input is the
IMPLEMENTATION'S OWN OUTPUT, so the oracle certifies the implementation's blind
spot along with its behaviour. `IntrinsicReceiverGridTests` asks Roslyn whether
a refused pair compiles, and the program it asks about is what
`ExpressionEmitter` wrote. Roslyn therefore cannot tell "this receiver has no
such operation" from "the emitter put the Trulic name into C# unchanged".

Measured: the emitter keys its intrinsic lowering on the NAME over emitted text,
and routes a name written without parentheses through that lowering only when
`IntrinsicMemberCalls.ZeroArgument` holds — seven of thirty-six. Every other
name reaches the `MemberAccessExpr` passthrough and emits the receiver followed
by the Trulic name, which the host rejects on a receiver that CARRIES the member
exactly as loudly as on one that does not. So 515 of the grid's 1093 refused
cells asked the host a question about the emitter and read the answer as a fact
about the receiver table.

The control that makes it visible is one cross, not one more oracle: run the
positive control — the template typing on a receiver that HAS the member —
against both spellings. Twenty-nine of seventy-two go red, and that red is the
finding.

The answer is a BASELINE rather than a second oracle. The 496 argument-taking
parenless cells are named against #834 and the 19 whose emitted member name is a
C# keyword against #830, with the mechanism sentence read from
`InvariantSweepTests` rather than restated, and asserted in both directions: a
baselined cell that starts compiling fails the build. The member-absence claim
then reaches only the 578 cells the emitter lowers, and says so in its own name.

Adding an oracle instead is what this instance is a record of. Three rounds each
strengthened the oracle on the axis just falsified — argument count, then
argument type, then the set of host codes that count as absence — and each new
oracle was silent on the axis the next round used, because all three read the
same emitted text. The fix is an owner, not a check: a receiver-keyed lowering
table replacing the suffix fallback, which #810's third comment names and which
is feature-sized.

The grid leaves two crossings unmade, and they are recorded here rather than
added to it. The receiver SHAPE is always a parameter, so a declaration-rooted
path (#823) and an alias chain (#631) are reached by probes and by a separate
alias corpus, not by the grid. And the argument TYPE on a CARRYING receiver is
not crossed at all:
the completion table is keyed on the member, so a map's `containsKey` is
completed with a string and `containsKey(1)` — CS1503, and no Trulic rule — is a
cell no gate here holds.

**A measured failure is not silence coverage.** The alias cells in
`IntrinsicReceiverGridTests` expected host compilation to fail for accepted
intrinsic calls. `AnAliasTypedReceiver_IsSilentAndCompiles` now requires a
clean Trulic check and host compilation; `AnAliasIntrinsic_RunsLikeItsBase`
crosses alias depth and receiver roots with execution against the base receiver.
That cube derives built-in receiver kinds; it cannot expose a declared enum
alias on an example-rooted field path. `TypedEnumProjectionTests` crosses that
declared receiver with alias depth, imports, receiver roots, and both spellings.
`MemberSurfaceAnalyzerTests.EnumAliasField_RefusesTheNonUniversalMember` pins
the refusal and location after the universal projection.

**An exemption can keep an obsolete reason.**
`IntrinsicReceiverGridTests.EveryUnslottedCell_SaysWhy` checks agreement between
the fixture and its exemption list, not whether the result still lacks a
declarable type. `EveryUnslottedCell_HasAnEntryResult` independently reads the
binder result. It rejects the obsolete `String.split` exemption;
`StringSemanticsE2ETests.SplitResults_AreListsAcrossEveryLoweredPosition`
holds the result to a list value.

A fourth shape reads the implementation's COMPILED DECISIONS as its axis.
`CoLoweredKindConvergenceTests` derives the node kinds one emitter case
co-lowers out of `Trulic.Compiler.dll`'s IL, and crosses them against the node
kinds each analyzer type-tests. Nothing lists a node kind, so a kind joins a
class the day an emitter lowers it. What the read cannot see is stated here,
because a gate over compiled decisions is silent about every decision the
compiler does not compile into a type test.

**A shared source location is not shared payload treatment.** The witness boundary is pinned by `CoLoweredKindConvergenceTests.Witnesses_ExcludeOnlyProvenLocationUse` and `SourceLocationRecorders_AreUtilities`. The audit excludes direct location reads and proven single-argument static wrappers, while retaining unused inputs, payload reads, node escapes and unsupported uses. Excluding a utility does not stop the walk to its callees.

**A dispatch by NAME is invisible.** The intrinsic tier keys its table by member
name and the emitter writes every other member access verbatim, which #1036
states as the cause of its seven children. A lowering chosen that way emits no
`isinst`, so the two spellings it merges never become a class and no analyzer
can half-reach them. The same holds for a `switch` over a string, a dictionary
of handlers and any `dynamic` dispatch. The derivation reads `isinst`,
`castclass` and a generic call's type arguments, and that is the whole of it.

**A type test says the analyzer MENTIONS the kind, not that the rule HANDLES
it.** Measured at `50aadce`: `TaintAnalyzer` carried two `case WithExpr with:`
arms, so the crossing read it as reaching `WithExpr`, and the defect #1000 fixed
was that its taint rule treated a construction and did not treat a `with`
update. A rule that reaches a node kind and decides the wrong thing about it is
outside this axis altogether.

**A type test in a helper the rule never asks reads as a half-reached class.**
Measured in the #690 triage: `OrderabilityAnalyzer` and `RejectionRowAnalyzer`
"reach" `ExprStatement` only through `NumericNarrowingAnalyzer`'s constant
test, and an analyzer that builds a `ModuleAnalysis` "reaches" the dotted-name
kinds inside it. The crossing cannot tell such a row from a defect, so a row
the triage reads as a PASS-THROUGH is not taken on trust:
`CoLoweredKindConvergenceTests.EveryPassThroughExemption_StillReachesTheUnhandledSibling`
writes the analyzer's violation inside the member it does not classify and
requires the diagnostic. The triage found one row that is a defect (#1118); see
its probe.

**A read of the typed table reads as classifying every kind the typing pass
classifies.** Measured in the #1374 review: `MemberSurfaceAnalyzer` read
`analysis.Typed`, whose getter runs the whole `Typer`, and the crossing credited
it with `BinaryExpr`, so its half-reached row (#1036) retired although its rule
judged nothing new. `HelpersBelow` stops at the table's owners; the analyzer
walk does not. Drawing the boundary there adds 59 half-reached rows across 13
analyzers when it stops at the `Typed` getter, and 65 across 14 when it stops at
every method of `Typer` and `TypedModule`: most of those analyzers reach their
`match` and `table` kinds only through the table.
That is an accepted limit: a row an analyzer reaches through the table may
retire without a change to its rule. `MemberSurfaceAnalyzer` takes the table's
answer from its caller, `SemanticAnalyzer`, and keeps its row
(`CoLoweredKindConvergenceTests.EveryAnalyzer_ReachesAWholeCoLoweredKindClass_OrTheBaselineNamesIt`).

**A marker cell whose diagnostic comes from a different walk than the one its
exemption names.** Measured in the #690 triage review: the `ComplexityAnalyzer`
cell put a `table` under the arm-body wrapper, and TRULIC3005 for a table comes
from `CollectTables`, not from the counting walk the exemption names. With the
counting walk stopped at `ExprStatement`, the cell stayed green. The cell now
uses an `if` whose conditions the counting walk scores, and the same mutation
fails it. A pass-through cell proves the walk its reason names only when that
walk produces the diagnostic.

**An analyzer that CONSTRUCTS the partner kind emits no type test.** This is the
mirror of the name-keyed dispatch above, arriving from the analyzer side, and it
produced a row in the shipped baseline. Measured: `ComparisonOperatorAnalyzer`
reaches `BinaryExpr` by BUILDING one and handing it to the owner that judges it,
so no `isinst BinaryExpr` is emitted and the crossing reads the analyzer as
blind to a kind it in fact decides. A delegation through a constructed node is
invisible to an `isinst` read in the same way a lowering chosen by member name
is.

**"Reaches" excludes what the binder decided on the analyzer's behalf.**
`Binding.ExpressionTypes` types an expression for its callers and type-tests 16
node kinds doing it, and more than half the `*Analyzer` files call into it.
Counting those tests as the analyzer's own made the number mean "the binder
typed it for me", which is weaker than the limit above rather than stronger, so
the typer joins the shared traversals the closure stops at. Measured at the
looser definition, reading it in carried 51 crossings that no analyzer had an
opinion behind.

**The gate measures the analyzers that exist, and the POSITIONS are a different
axis.** #993's defect was that no rule refused a capability the caller lacks,
and there is no half-reached class for a rule nobody wrote. #994's was a walk
that read an arrow's guard and its `with` update and never its target payload —
a POSITION, which
`BindingWalkConvergenceTests.EveryAstEdgeAnEmitterLowers_IsReachableFromTheBinderRoots`
computes and this gate does not; no `CodeGen` method type-tests
`TransitionArrow` at all, so that position is outside this gate's population by
construction.

The exclusion is ONE-SIDED, and that is a decision rather than an oversight. A
shared traversal is kept out of an ANALYZER's reach because it answers for every
kind; it is NOT kept out of the WITNESS side, so a binder helper may witness a
class — `ExpressionTypes.ArmBoundNames` is the sole witness of one of the six.
The two sides ask different questions. On the analyzer side the question is what
THIS analyzer classifies, and a traversal answers it for nobody. On the witness
side the question is whether ONE dispatch method sends two kinds to one
treatment, and a shared helper can be exactly that treatment. Applying the
exclusion symmetrically would drop that class and 5 of the 43 crossings, for a
reason about the helper's owner rather than about what the case does.

A jump table IS followed: `Il.ControlFlow` decodes every `switch` case target
into a leader and a successor, so a case body is neither folded into the
fall-through block nor attributed to the wrong arm.

The decision is an **accepted limit** for each of these, and the second is what
keeps the gate honest about its own strength: it is a necessary condition on an
analyzer's coverage, never a sufficient one. The class's own summary and its
failure message both say so where a reader meets them, and the gate's acceptance
measurement — five Phase 2 defects, none of them red before its fix — is in the
pull request that added it rather than restated here.

A proof of a landing (#751, ADR-0042) is read from the same encoding that
states the alias's checks, so a defect in that encoding proves its own
blind spot, and the `Verified` row cannot say so. The decision is a
**mechanism**: a proven landing keeps its run-time check, and a row or a
sample that throws there is the soundness alarm `TRULIC3021`, an error a
project config cannot lower. The host's run is the independent side.
`LandingRunFailureTests.AProvenLandingThatThrows_RaisesTheSoundnessAlarm`
states such a run, because no proof the gate makes today is wrong, and
`LandingRunFailureTests.AThrowAtAnUnprovenLanding_AddsNothing` keeps the
alarm off a landing whose `TRULIC3020` already explains the throw. The alarm
fires only for an input that a row or the sampler runs.

### No executable counterpart

A help snapshot can preserve a rewrite that does not analyze.
`AliasHelpApplicabilityTests.EveryHelpAlternative_IsCoveredByAnAdviceRoute`
inventories every alias-mixing help alternative from the producer.
`AliasHelpApplicabilityTests.EveryAdviceRoute_HasACleanRewrite` checks whole
diagnostics and clean rewrites across payloads, containers, chains and imports.
The help uses words; the inventory rejects code spellings and unknown templates.

The decision is a **set of narrow mechanisms plus an inventory**, and the
narrowness is the point. `ProseSeverityClaimTests` checks a `TRULICNNNN` code
beside a severity word against its raise site. `DerivedProseClaimTests` checks
“N [deliberately] overridable band-2 code(s)” against
`ConfigSeverityPolicy.IsOverridable`. It also checks “BuiltIn is/as [a]
[ScalarClass.]Class” against `SymbolTable.AllBuiltInTypeNames` and
`MatchPatternPolicy.ClassOfType`. Optional backticks and XML `c` wrappers are
the only markup those two grammars accept.

The derived-claim gate scans tracked C# comments, Trulic source, and Markdown
under `src/` and `docs/`. A separate filesystem walk bounds that population.
The severity gate counts each declined population against a floor and takes its
census denominator from git.

Paraphrases and claims about decisions remain review-only. A measurement claim
names the test that re-takes it. A pronoun stays in the same sentence as its
referent, or the sentence repeats the noun. Design-search narration and a
pronoun whose meaning depends on a neighbouring sentence have no executable
counterpart. [AGENTS.md](../../AGENTS.md) points to the citation gates that
define the remaining boundary, and
`CitationIntegrityTests.Citation_LimitIsRecordedNotHidden` records the cost of
the paraphrase gate that was declined.

### Never executed

Different pushes can select different gates.
`CiChangeSelectionTests.PushRuns_KeepTheirOwnConcurrencyGroup` pins their separate
groups; GitHub evaluates those expressions and schedules the runs.

An extension test-file citation can resolve even if the file contains no tests.
The [output inventory's resolution limits](output-validation-inventory.md#what-holds-this-file-and-what-does-not)
distinguish file existence from executable assertions.

A path fixture can mean different things on different platforms. `\\server\share`
is a remote path on Windows and a file name on the Linux CI host, so CI never
ran the remote lookup. `SourceFileLocatorTests.A_Remote_Recorded_Path_Probes_Only_The_File_Name_Beside_The_Assembly`
records the probe arguments, and gets the same result on every platform.

The decision is a **mechanism**. A documentation snippet's `verify` rows run
rather than merely compile, the opt-out is an `emit`-gated `no-verify` fence
flag under [ADR-0017](../adr/0017-spec-honesty-cuts-and-rejections.md)'s
policy, and rows outside the executed set are counted rather than hidden
(`DocsSnippetsCompilationTests`). A surface with no CI job that runs it is the
same axis one layer up, and AGENTS.md § Testing guidelines states that
separately.

## May the mutation baseline fail, and at what threshold

**A complete compiler-unit-suite score below the configured floor fails.**

Plain `dotnet stryker` applies the compiler config's floor to the whole compiler.
Targeted and changed-file commands must pass `--break-at 0`; their subset score
cannot answer for the whole project. The manually dispatched hosted workflow
does the same for each shard, then applies the config's floor to the combined
score only after all shards produced scored reports.

`WorkflowMutationThresholdTests` reads the config and every hosted Stryker
argument. `WorkflowMutationHonestyTests` executes the aggregate over incomplete,
below-floor, at-floor, and above-floor reports. The derived refusal modes live in
the blind-spot map. Runtime keeps a zero floor and only validates its report.

Counts alone cannot establish shard identity: an unexpected report can replace a missing shard without changing either count. `WorkflowMutationHonestyTests.ReplacementReports_RefuseWithTheEntireOutputContract` checks this refusal and the unchanged README. `WorkflowMutationHonestyTests.TheExpectedShardCount_IsTheMatrixLength` compares the complete publication population with the independently parsed workflow matrix.

The floor is scoped to `Trulic.Compiler` judged by `Trulic.Compiler.Tests`. It
does not measure the repository, absent behavior, prose, or mutation operators
Stryker cannot generate. The badge sentence and map state those limits.

## What holds this file, and what does not

**Gated.** `UnfalsifiableSurfaceTaxonomyTests` holds the axis table's
membership against `docs/testing/`, both ways: every document there is the home
of exactly one axis, and every axis names exactly one home — a document that
resolves, or a test class, whose existence the citation gate below then holds.
An axis homed in two places has no home, because the next instance has nowhere
to land, and that fails too. Every decision cell is exactly one of the
three words above rather than a sentence containing one, so a row with no
decision fails instead of reading as one. The count is
asserted rather than described, and the sentences carrying it are found rather
than listed: the gate reads the axis table, then reads this file and AGENTS.md
for any sentence counting axes, and fails naming each one that disagrees. So an
axis arriving moves every sentence that counts them, including one written in
the same commit as the gate. The mutation answer is held by
`WorkflowMutationThresholdTests` against both surfaces named in that section —
and the workflow half is asserted to have EXECUTED, because every Stryker
argument the hosted run passes arrives through a matrix reference and a
reader that never expands one reports on an empty command line. That class also pins
its own membership of the draft-proof CI job, against a filter anchored to a
namespace prefix, so neither a rename nor a new draft guard can drop it out in
silence. That every OTHER selected class does the same is derived rather than
remembered: `WorkflowDraftGateTests` crosses the committed filter with the
assembly and names a selected class carrying no pin, and re-takes over the whole
assembly that nothing enters that job by a METHOD name — which is how a claim
used to leave it on a rename with every suite still green. That class holds the
other half of the same mitigation too: a guarded job is skipped on a draft, so
the trigger list must keep the event that ends the draft. What no offline test
can take is what a merge then DOES with those checks, and which of them a
ruleset requires; that class's `What it does not hold` states each such fact
beside the half of it the workflows do supply, rather than reasoning from it.
Every test type named
anywhere in this file, outside a link to another repository, resolves to a type the projects compile
(`CitationIntegrityTests.EveryCitedTestTypeExists`), so a mechanism cited here
cannot be renamed away.

**Cited, not gated.** Each axis's reason points at the mechanism or the audit
that owns it. Nothing here re-derives what those owners already hold, and each
of the three homes states its own gated and ungated halves.

**Neither, and knowingly so.** The six axes are judgement. The gate asserts
that there are six and fails when that stops being true, but nothing derives
that these are the right cuts, or that a new instance belongs to one of them
rather than to a seventh — and the day a seventh is real, the honest edit is a new
row, not a new file. This file cannot close that from
inside, because the judgement half of a taxonomy has no owner above it to ask.
What a gate can do is bound the POPULATION and say which half is which, and
that is what the gate and these three paragraphs are.

Refs #864, #865, #866, #846, #847, #867, #755, #615, #608, #793.
