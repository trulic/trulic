# Output-validation inventory

Every surface that produces user- or host-facing output must be pinned by its
**whole output**, not by non-emptiness or a substring (see the testing
guidelines in `AGENTS.md`). This table is the audit of how each surface is
validated today and the test that does it. Update it when you add an output
surface or change how one is pinned.

The audit was prompted by mutation baseline run #32 (64.17%), where String and
Statement mutations — output text that no assertion pinned — were ~67% of all
surviving mutants.

This is the **pins nothing** axis of
[the unfalsifiable-surface taxonomy](unfalsifiable-surface-taxonomy.md). Ask its
question of every row below; AGENTS.md § Testing guidelines states it.

## Pinning strategies

| Strategy | What it pins | Mutation classes it kills |
|---|---|---|
| **Golden snapshot** | Exact emitted text, byte-for-byte | String, Statement, most others in emitted text |
| **Structural dump** | A deterministic field-by-field dump (token stream, AST) including spans | String, Statement, Equality, span/position arithmetic |
| **Round-trip** | Behaviour of emitted code (emit → compile → execute → assert result) | Statement, Logical, Arithmetic, Equality in emitted logic |
| **Schema + semantic** | JSON artifact shape against `doc-artifact.schema.json` plus targeted value assertions | Structural drift; complements a golden |
| **Stated properties** | Each contract the output must hold, asserted directly — preferred over a golden wherever the contract can be stated, since a stated property fails with a sentence and a golden fails with a diff (AGENTS.md § Testing guidelines) | Whatever each property names; a property suite kills what its assertions cover and nothing more, so the set has to be argued rather than assumed |
| **Reference-implementation equivalence** | Every value of an optimized producer against a simpler reference kept in the test project, over generated inputs | Any mutation that changes a computed value; complements a golden, which alone only covers the shapes it enumerates |

A substring/`Contains` assertion or a bare non-emptiness check pins **nothing**
beyond the one fragment named — treat it as unpinned.

## Inventory

| Output surface | Producer | Strategy | Pinned by |
|---|---|---|---|
| CI telemetry command output, resource limits and population comparison JSON | `.github/ci/measure.sh`, `eng/ci-performance/check-resources.sh`, `eng/ci-performance/compare.cs`, `eng/ci-performance/abba.sh` | Exact stdout/stderr and exit preservation; whole comparison JSON and resource contracts; population/count rejection; ABBA order and failure propagation | `.github/ci/test-measure.sh`, `.github/ci/test-compare.sh`, `.github/ci/test-resources.sh`, `.github/ci/test-abba.sh` in the workflow-gates job |
| Mutation report commands and publication files | `MutationReportAdapter` | Whole contract tuples, exact replacement-artifact refusals, exact Runtime errors, fresh-process stdout/stderr and file bytes | `WorkflowMutationHonestyTests` |
| Trulic Markdown preview HTML and editor tokens | `vscode-extension/src/markdown.ts` and the Markdown injection grammar | Whole-output HTML assertions, escaped-source round-trip for the README example, and token assertions against a pinned Markdown host grammar | `vscode-extension/test/markdown.test.ts`, `vscode-extension/test/markdownGrammar.test.ts` |
| Emitted C# (per language form) | `CSharpEmitter` and member emitters | Golden snapshot | `CodegenSnapshotTests` (`Snapshots/<form>.cs`) |
| Emitted C# (compiles) | `CSharpEmitter` | Round-trip (compile) | `CodeGenCompilationTests` |
| Emitted C# (behaves) | `ExpressionEmitter`, `ParserEmitter`, function emitters | Round-trip (execute) | `EmittedCodeExecutionTests`, `CodeGenExecutionTests` |
| Branch/guard trace instrumentation (emitted `RecordBranch` / `RecordGuard` ids and outcomes) | `ExpressionEmitter` | Golden snapshot + round-trip (recorded fingerprints of executed verifies) | `CodegenSnapshotTests` (`branch-instrumentation.cs`, `match-guard.cs`), `GuardTraceCoverageTests` |
| Generated parser (`ParserEmitter`) | `ParserEmitter` | Golden snapshot + round-trip | `CodegenSnapshotTests` (`parser.cs`), `BoundaryParser*Tests` |
| JSON written by a union with type cases (`{ "case": …, "value": … }`, its converter's `Write`) | `WireFormWriter` | Round-trip (execute): each JSON text deserializes through the union's parser and serializes back to the same bytes, over an alias case, a built-in case, an inline union case, a nested union with type cases, a shape of `Instant`, `Duration`, `List` and `Option` fields, and an inline case with an alias and an `Option` field | `TypeUnionE2ETests.TheValue_RoundTripsThroughTheTaggedWireForm` |
| Manifest (`compile`-discoverable surface) | `ManifestEmitter` | Golden snapshot | `ManifestEmitterGoldenTests` (`Snapshots/manifest-language-tour.txt`) |
| Emitted ordering of two values (every site: a `verify` row's four operators, an alias's `CompareTo`, a raw `String` comparison, a parsed map's key order) | `CommonEmitter.OrderingCall` / `OrderingComparer` + `TrulicOrdering` | Stated properties over the UNIT two values order in (the lexicographic order of the code-point sequences, zero exactly on ordinal equality, antisymmetry, transitivity, agreement with `CompareOrdinal` on surrogate-free text) over a hand-listed corpus and a derived grid of every unit sequence of length <= 3 + a derived gate over the emitters' own string literals and the runtime's call edges and field loads + round-trip (execute under three cultures) | `TextCodePointOrderTests`, `OrderingSeamConvergenceTests`, `StringOrderingSeamE2ETests`, `StringOrderingTests` |
| Manifest `ClaimDescriptors` (the undischargeable `verify … forall` tier, ADR-0024) | `ManifestEmitter` | Whole-field emitted-text pin + round-trip (compile, load, read the records back) + name agreement against the verifier's own entry names | `ManifestClaimDescriptorTests`, `ManifestClaimDescriptorE2ETests`, `ClaimEntryNamingTests` |
| Markdown documentation | `DocumentationMarkdownEmitter` | Golden snapshot, including marked private sections | `DocumentationMarkdownEmitterTests`, `CodegenSnapshotTests` (doc forms), `PrivateDocumentationTests` |
| Documentation index page (`README.md` in `docs/generated`) | `DocumentationMarkdownEmitter.EmitIndex` | **Stated properties** + two whole-page pins (the nested tree, and the golden). The properties over the rendering: every module appears exactly once (counted by its link target, so a module name that is a prefix of another still counts one); the tree heads a name prefix two or more modules share and collapses a one-child chain into one entry, pinned whole over a fixture with a module that is also a prefix; headings stop at level six; entries sorted, entries before subgroups, asserted from shuffled input over a fixture Ordinal and OrdinalIgnoreCase order differently; each link target is the file name the per-module `Emit` writes; every entry is exactly one line; the summary is the rationale's first sentence, uncapped and never elided; the sentence rule cuts at a terminator and a space unless the next character is lowercase, with both limits that rule does not reach asserted rather than described; a backslash-escaped terminator never cuts, and an escaped backslash before one leaves it live; text with no terminator renders whole; `_no rationale_` where a module declares none versus `_empty rationale_` where it declares an empty one, and `no claims` versus `no result` kept apart so a module whose verification never ran is not reported as claiming nothing; the summary carries the same tracker substitution the page applies to the rationale body; a sentence cut never lands inside a `[text](target)` link, the one construct a cut damages rather than blemishes, with the stray delimiter a cut may leave in a code span or an emphasis run pinned as the accepted cost, and delimiters that pair only across the boundary asserted not to suppress the cut; a pipe reaches the entry unescaped, because a list item has no cells; the badge present exactly when verification ran; the derived-view section present exactly when a run writes one. The write path — every rendered link resolving to a file the same run wrote AND every page the run wrote being linked, checked in both directions, and a claim owned by a declaration rather than a function carrying the same verdict in the index, on the module page and in `docs.json` — is CLI-level, since none of it can go red from the emitter's side | `DocumentationMarkdownEmitterTests` (EmitIndex section, `Snapshots/docs-index.md`), `DocsIndexTests` |
| One-page HTML docs (`index.html` in `docs/generated`) | `DocumentationHtmlEmitter` over `MarkdownHtml` | Golden of the whole page for the full-coverage fixture, whole-section pins (sidebar, filter, trust, obligations), escape and link-scheme pins (`javascript:` and `data:` dropped, `</script` in the inlined Mermaid rewritten), and the vendored Mermaid file pinned by its sha256 | `DocArtifactGoldenTests.HtmlGolden_MatchesCommittedArtifact`, `DocumentationHtmlEmitterTests`, `MarkdownHtmlTests` |
| Trust section of a module page (`## Trust`), and the `trust` array of `docs.json` | `TrustReport`, `DocTrustEntries` | Whole-section pins per entry kind (extern reached, refused, sampled, contextual default, accepted survivor), and whole-section pins after a real `trulic compile`: the acceptance `--update-baseline` writes shows in the same build, a voided one does not, and a build that skips the mutation step, or a declaration whose rows failed, lists none | `TrustReportTests`, `DocTrustEntriesTests`, `MutationGateTests.TheAcceptanceAWrittenBaselineRecords_IsInTheSameBuildsTrustReport`, `MutationGateTests.AVoidedAcceptance_IsNotInTheTrustReport`, `MutationGateTests.ABuildThatSkipsTheMutationStep_ListsNoAcceptance`, `MutationGateTests.ADeclarationWhoseRowsFailed_HasNoAcceptanceInTheTrustReport` |
| The `docs/generated` folder a build writes | `DocsOutput` (Trulic.Cli) | Whole folder listing after a build: a stale page and a hand-made file and folder are gone, no staging folder outlives the build, a crashed build's leftovers are swept, a second build of the system waits while the first holds `.trulic/docs.lock` and touches no folder until it is free (a gated concurrency test), each `docs.formats` value writes exactly its files, `["json"]` warns `TRULIC4012`, and an unknown format stops the build with the previous folder untouched; the committed repo folder is pinned to exactly the files one build writes | `DocsFolderTests`, and the `trulic` CI job's `git diff --exit-code docs/generated mutation-baseline.json` after a cold `--update-baseline` build |
| Private HTML declaration anchors | `DocumentationHtmlEmitter` | Exact anchor population, uniqueness, and agreement with whole Markdown and JSON fixtures | `PrivateDocumentationTests` |
| Rejected call kind identity | `CapturingRunContext` | Qualified kind and call-exit assertions through execution, exact row/subject/callee evidence mapping, and result-schema conformance | `OutcomeObligationTests`, `PrivateRejectionEvidenceTests`, `VerificationResultSchemaTests` |
| Doc JSON artifact | `DocumentationJsonEmitter` | Schema + semantic + golden, with visibility and obligation consistency | `DocArtifactSchemaTests`, `DocArtifactGoldenTests`, `PrivateDocumentationTests`, `OutcomeObligationTests` |
| Mermaid diagrams | `MermaidEmitter` | Whole-output assertions without line-ending normalization; composed-page carriage-return rejection | `MermaidEmitterTests`, `LifecycleAcceptanceTests` |
| Token stream | `Lexer` | Structural dump | `TokenStreamGoldenTests` (`Syntax/Snapshots/<fixture>.tokens`) |
| AST (declarations + expressions) | `TrulicParser` | Structural dump | `AstDumpGoldenTests` (`Syntax/Snapshots/<fixture>.ast`) |
| Formatter output | `Formatter` over the `DocBuilder` family | Golden snapshot + idempotence + AST preservation (the output re-parses to the same tree, under every indent style at a wide AND a narrow width) | `FormatterSnapshotTests`, `FormatterIdempotenceTests`, `FormatterCorpusRoundTripTests` |
| The completeness of that corpus — every AST kind the formatter prints | `DocBuilder` family + the snapshot corpus | **Derived** convergence gate. Every concrete `AstNode` subtype must be built by a corpus fixture. A subtype no parse produces carries a staleness-checked reason. No fixture may print the unsupported-node marker at any layout | `FormatterNodeKindCoverageTests` |
| Formatter parenthesis decisions (every site, not only `DocBuilder.Prec`) | `DocBuilder.Expressions`, `DocBuilder.Functions` | Three **derived** per-cell properties and no stored text: the render re-parses to the same tree, so a needed parenthesis cannot be DROPPED; every parenthesis pair the render holds is REQUIRED, tested by removing it and re-parsing, which is the only side that sees a parenthesis the printer ADDS; and the render writes no two spaces in a row, which is the token spacing a tree comparison cannot see. The redundant pairs the printer writes today are recorded by IDENTITY — the cell each one lives in, named in the grid's own shape-and-position coordinates — and not by total. A total cannot see a SWAP: one branch stops writing a known pair, another starts writing one elsewhere, and the total is unchanged while two cells print differently. They are recorded, not fixed: removing one changes what users see. Three **derived** axes: the binary operators the lexer and parser agree on; every AST kind the expression printer has an arm for; one leaf spelling of each token kind, which carries the LEXEME. Each crosses every position, and each shape nests inside itself. The positions come from the AST edges of every kind ANY of the formatter's printers renders, and a second gate makes each printer name the position that reaches it — printer-level, not branch-level | `FormatterPrecedenceGridTests` |
| Formatter output for a comparison the parser gave a left operand (`match` / `table` pattern, colon-bound `is { … }` entry, nested structural block) | `ComparisonPatterns` + `DocBuilder.Expressions`, `DocBuilder.Functions` | Per-cell re-parse to the same tree, plus **derived** layout rules over the same cells, so no text is stored. No rule asks the printer — a rule that re-renders takes both sides from the subject. The rules: no line past the width where the TEXT shows a break; indent depth EQUAL to the nesting the delimiters carry; no trailing whitespace; exactly one trailing newline; blank lines as separators only; the trailing comma a break adds, which the tree comparison drops with the source flag; idempotence at one width. The rules say whether a layout is legal, never WHERE the printer breaks — the snapshot fixture is the only pin on break placement for this construct. Each cell renders wide AND narrow, because the nested block prints on one line at the default width. The axes are derived: positions by BACKWARD reachability through the parser's own call graph, which climbs past an excused method so a production routed through one cannot hide; operators and chain connectors probed at each position; and the tail's root against the block path crossed two-sided. A small snapshot fixture keeps a human-readable rendering of the representative shapes | `FormatterComparisonInverseGridTests`, `FormatterLayoutInvariantsTests`, `Snapshots/precedence-parens/comparison-inverse.*` |
| Rendered diagnostics | `DiagnosticRenderer` | Golden snapshot | `MessageSnapshotTests` (`MessageSnapshots/*.snap`), `samples/bad/expected/` |
| Diagnostic-code registry | `DiagnosticCodes` | Golden snapshot + contract | `DiagnosticCodeContractTests`, `DiagnosticCodes.Snapshot.txt` |
| Rendered witness values (`trulic compile` counterexamples) | `WitnessPrettyPrinter` | Whole-string assertion per witness kind (primitive, shape, list, map, union), including the multi-line block's exact layout | `WitnessPrettyPrinterTests` |
| Proof assumption evidence (`TRULIC3018`, docs, and cache) | `ProofEvidenceFormatter` | Whole-string assertions for vacuous, unused, and unavailable reports; structured per-obligation core and unused sets with exact counts; schema conformance for the result shape | `UnsatCoreEvidenceTests`, `VerificationResultSchemaTests` |
| Rendered execution trace (`trulic compile` failure traces) | `ExecutionTraceRenderer` | **Substring** — the tests select a line and assert what it contains or starts with. By this inventory's own rule that is unpinned: every other character of every line is free to move. The renderer's output reaches a user through `CompileVerifyCommand`, so this is a surface with an audience and no whole-output pin | `ExecutionTraceRendererTests` |
| TRX / JUnit export | `TrxExporter`, `JUnitExporter` | Semantic (full state → outcome mapping; counters ↔ per-test outcomes) | `ResultExportersTests` (`Trx_Summary_Counters_Match_Per_Test_Outcomes`) |
| Cobertura coverage report | `CoberturaExporter` + `TrulicCoverage` | Golden (inline whole-document, with the `proven` marker and a dead line left out) + round-trip (exact per-line/per-outcome hits and evidence from executed verifies and proven claims) | `TrulicCoverageTests` (`CoberturaReport_PinsTheWholeDocument`, `CoberturaReport_CountsAProofInHits_AndMarksTheProofOnlyLine`, `CoberturaReport_OmitsTheDeadLine_AndTheDeadOutcome`, alignment tests), `CompileCommandTests` (`Coverage_*`, `DeadOutcome_*`), `OutcomeObligationTests` (TRULIC3005: every outcome owed a row) |
| Dead-outcome diagnostic and its fix (`TRULIC3022`) | `DeadOutcomeRule`, `DeadOutcomeRemoval` | Whole-message assertions per outcome kind, a rendered snapshot, and whole-source pins of each removal | `DeadOutcomeRuleTests`, `MessageSnapshots/verification-unreachable-outcome.snap`, `DeadOutcomeRemovalTests`, `CompileFixCommandTests` |
| Bootstrap stage-0 snapshot (`src/Trulic.Compiler/Generated/`) | `CodeGenPipeline.EmitProject` over compiler-internal `.trulic` modules | Golden snapshot + stale-file detection (ADR-0018) | `BootstrapSnapshotTests` |
| Transitive Logic Hash (proof-cache keys) | `LogicHasher.ComputeTargetHashes` | Golden (exact per-shape hashes) + reference-implementation equivalence | `LogicHasherTransitiveFoldTests` |
| Emitted C# for a `match` / `table` pattern (variant destructuring, guarded and unguarded) | `ExpressionEmitter.EmitPattern` | Golden snapshot + round-trip (compile AND execute, asserting the destructured payload) | `CodegenSnapshotTests` (`match-destructure.cs`), `CodegenSnapshotCompilationTests`, `UnionPayloadDestructuringE2ETests` |
| Emitted C# for a variant pattern whose subject is scoped, not a parameter (read model fact, refined-alias `check`, alias/module-qualified spelling) | `UfcsRewriter` scope construction + `QualifyVariantPattern` | Golden snapshot + round-trip (compile AND execute, asserting the arm the pattern selected) | `CodegenSnapshotTests` (`readmodel-match.cs`, `alias-union-check.cs`), `CodegenSnapshotCompilationTests`, `ProjectionHandlerPatternE2ETests` |
| Emitted C# for a lowered UFCS call, per emit target (functions class, shape/entity record, alias struct, transitions class, read model fold) | `UfcsRewriter.QualifyCrossModuleCall` | Golden snapshot + round-trip (compile AND execute, asserting the called function's answer) + per-target emitted-text assertions — the alias target fails silently, so compiling is not enough | `CodegenSnapshotTests` (`ufcs-emit-target.cs`), `CodegenSnapshotCompilationTests`, `UfcsEmitTargetE2ETests` |
| Rendered `<remarks>` rationale on an emitted functions class | `CommonEmitter.EmitRationaleXmlDoc` | Exact pin of the whole doc block through the class line + XML parse of the block (escape, paragraph split on blank and whitespace-only lines) + absence pins (no rationale, empty rationale, no functions) + Roslyn parse that a U+2028/U+2029/U+0085 in doc text adds no member + bootstrap golden | `CSharpEmitterTests.ModuleRationale_EmitsRemarksOnFunctionsClass`, `CSharpEmitterTests.ModuleRationale_EmptyBlock_EmitsNoRemarks`, `CSharpEmitterTests.ModuleRationale_WithoutFunctions_StaysOutOfTheCSharp`, `CSharpEmitterTests.ModuleWithoutRationale_FunctionsClassHasNoRemarks`, `CSharpEmitterTests.XmlDocText_WithCSharpLineSeparators_StaysInsideTheComment`, `BootstrapSnapshotTests` |
| XML doc comments on emitted C# (the `///` summary, Markdown rendered) | `CommonEmitter.EmitDocComment` over `XmlDocMarkdown` | Whole doc-block pins (code span, cref, paragraph and list rendering; the function comment is the summary alone, with no verify row or its literal; a type comment is the summary alone) + compile-and-read-back: the emitted crefs bind in the documentation file C# writes, each to the declaration it names — imported ones through the imported module's prefixed namespace, bare and alias-qualified, and generic ones as `Name{T}` — no cref warning appears, and an undeclared name stays `<c>`; an example member's summary renders its Markdown (cref, paragraphs, list) and compiles + bootstrap golden | `CommonEmitterTests.EmitDocComment_*`, `ExampleDocXmlCompilationTests`, `CSharpEmitterTests.DocComment_RendersMarkdown_AndLinksDeclaredNames`, `CSharpEmitterTests.FunctionXmlDoc_IsTheSummaryAlone_WithNoVerifyRow`, `CSharpEmitterTests.TypeXmlDoc_IsTheSummaryAlone`, `XmlDocCrefCompilationTests`, `BootstrapSnapshotTests` |
| LSP hover | `HoverProvider` | Whole-output pins: entity signature and summary, module rationale on the module name, the status line counting rows and claims by outcome from the state store, pending before any result, and no status line on a declaration without claims; the mutation part read from the build's results file (every outcome counted, joined to the row counts, `pending` once the rows changed, absent without results), with the editor's hashes pinned to the values the build stores | `HoverHandlerTests`, `MutationStatusTests` |
| LSP **Add verify row** quick fix | `TrulicCodeActionHandler` + `VerifyRowInsertion` | Whole-file pins of the applied edit (into the last verify block; a new `verify "boundary"` block before a body on its own line, after a header that ends with `{`, and into a one-line block); offered only on the survivor's `TRULIC3017` diagnostic, which it lists, and not once the declaration changed since the build | `MutationStatusTests` |
| LSP `TRULIC3017` survivor diagnostics | `MutationStatus.Survivors` + `TrulicLanguageServer.BuildMergedDiagnostics` | Whole published list: the build's message and severity at the edit, placed by the variant's identity so it follows its site when a line is added above the declaration or a comment, blank line or space inside it, and none once the rows changed, for an accepted survivor, or for one the config silenced | `MutationStatusTests` |
| Emitted C# for a documentation example marked `trulic emit` | `CSharpEmitter` + `ManifestEmitter` | Round-trip (compile AND execute, asserting every authored row's four-state verdict) + exact pins on the executed set, the row count, and the whole-module claims left out of it + an exact pin on the population of this row's own Surface cell, the `ignore` half its opt-out gate leans on, + the `no-verify` opt-out under [ADR-0017](../adr/0017-spec-honesty-cuts-and-rejections.md): its set pinned exactly, each opt-out's two preconditions swept over the corpus, and the flag's effect on the executed set held in both directions by synthetic blocks — no corpus block carries the flag, so every corpus-wide assertion about it passes with the flag removed from the extractor | `DocsSnippetsCompilationTests.EveryEmitGatedSnippet_EmitsCompilableCSharp`, `.EveryExecutedSnippet_VerifyRowsHold`, `.VerifyExecutedBlocks_AreExactlyTheExpectedSet`, `.ClaimsBesideTheRows_AreCountedNotHidden`, `.RowsOutsideTheExecutedSet_AreCountedNotHidden`, `.VerifyExecutionOptOuts_AreExactlyTheExpectedSet`, `.EveryVerifyExecutionOptOut_IsEmitGatedAndCarriesRows`, `.AnOptedOutBlock_LeavesTheExecutedSet`, `.ARowlessBlock_CannotBuyTheOptOut`, `.EmitGatedBlocks_AreExactlyTheExpectedSet`, `.NoBlock_IsBothIgnoredAndEmitGated` |
| The check-passes ⇒ emit-compiles invariant over the construct space | `SemanticAnalyzer` + `CodeGenPipeline.EmitProject` (domain AND manifest emission, canonical ordering) | Intent-classified matrix + turnstile baseline (every cell must analyse clean AND compile, or be refused with a Trulic diagnostic; known disagreements are committed with issue links and Roslyn fingerprints, asserted in both directions) | `ConstructMatrixTests` (`ConstructMatrix/matrix-baseline.txt`) |
| The same invariant on captured review repros | `SemanticAnalyzer` + `CodeGenPipeline.EmitProject` (domain AND manifest emission, canonical ordering) | Per-probe classification manifest with pinned refusing code / Roslyn fingerprint, turnstile in both directions | `ProbeCorpusTests` (`probes/*/expected.txt`) |
| Emitted C# for an import-qualified reference (alias / module short name / full module path) | `ExpressionEmitter.EmitQualifiedIdentifier`, `ManifestEmitter.ExtractVariantTypeName` + the `emits` expectation | Differential whole-output (every qualifier spelling emits the same C# as the unqualified one) + round-trip (compile AND execute) | `QualifiedVariantReferenceE2ETests`, `ImportQualifierStrippingTests` |
| Emitted C# conversions for an alias-of-alias chain (one implicit operator per deeper hop, each hop's components spelled in the OWNER's scope) | `CSharpEmitter` alias loop + `VariantDomains.AliasBaseChain` + `CommonEmitter.ResolveType`'s qualify hook | Golden snapshot + round-trip (compile) — compile-success alone cannot see WHICH type a bare hop bound to when a same-named local also exists, and a substring pin cannot see an added or lost operator | `CodegenSnapshotTests` (`alias-chain-local.cs`, all-local silence side), `CodegenSnapshotCompilationTests`, `AliasChainForeignHopE2ETests` (`AliasChainGoldens/foreign-terminal.cs`, `generic-terminal.cs`) |
| Emitted C# for a member path whose head collides with an import qualifier | `ExpressionEmitter.BuildImportedTypesByQualifier` + `Binding.BoundNames` | Emitted-text pin (whole path survives) + round-trip (compile AND execute, asserting the validator stays data-dependent rather than constant-folded) | `ImportQualifierShadowingE2ETests` |
| The same, for a binder inside a `verify` block | `ManifestEmitter` + `Binding.ExpressionRootEnumerator` | Emitted-text pin (the arm keeps its whole path) + **verification-outcome differential** (the same fixture in both polarities must report `Failed` / `Verified`) — a compile-only assertion cannot see the mis-strip, which constant-folds the claim | `ImportQualifierSpecificationBlockTests` |
| The same, for a binder inside an `example` value (shape AND entity) | `ShapeEmitter.EmitExample` / `EntityEmitter.EmitExample` + `Binding.ExpressionRootEnumerator` | Emitted-text pin (the arm keeps its whole path) + **executed-value round-trip** (the shipped `Sample` is read back off the compiled assembly) in both polarities — the silent one compiles clean under either lowering and only the value distinguishes them | `ExampleBlockQualifierShadowingE2ETests`, `probes/593-example-block-*` |
| Mutation step output of `trulic compile` (TRULIC3017 lines, the summary line, the off / skipped / loss / baseline / stale-acceptance lines, including an acceptance the re-asked equivalence check now proves or disproves) | `MutationGate` | Golden (inline whole-output pins of everything after the summary table, without the docs line, at the harness's fixed 200-column profile) | `MutationGateTests` |
| Rendered CLI help, every command and branch (`--help` at each path: description, usage, examples, arguments, options) | `CliApp.Configure` registrations + Spectre's help renderer | Golden (one consolidated whole-document snapshot over every path the help walk discovers) + determinism gates — the render pins width, ANSI, colour system, unicode, interactivity, culture and application version, and those pins are ASSERTED (identical document under a hostile ambient console/culture; identical under two application versions; the build version must not appear at all, since MinVer stamps it per checkout) | `HelpRenderingTests` (`Snapshots/help-pages.txt`) |
| The CLI command tree itself — every shipped command reachable, exactly once | `CliApp.Configure` + its `CommandRegistration` record | Three independent derivations cross-checked as SETS, never by cardinality: the rendered help walk, the registration record (path → command type), and the assembly's concrete `ICommand` types; failures report the symmetric difference | `HelpRenderingTests` (`EveryShippedCommandType_IsReachableInTheCommandTree`, `EachShippedCommandType_IsRegisteredAtExactlyOnePath`, `RegistrationRecord_MatchesTheRenderedHelpTree`) |
| Checked proof result (`trulic compile --report proofs=`) | `ProofArtifactWriter` | Schema validation plus exact claim identity, file names, status, byte count, and complete Integer/Decimal/multirow file sets | `ProofArtifactCommandTests.ProofArtifacts_WritesCheckedIntegerDecimalAndMultirowArtifacts` |
| Proof refusal detail for intrinsic operations | `SmtExprEncoder.NameKeyedRefusals` | Exact whole-detail assertions for each refused intrinsic | `IntrinsicProofRefusalTests.EveryNewIntrinsic_RefusesWithItsNamedReason` |
| Mutation ratchet baseline file (`trulic compile --update-baseline`) | `MutationRatchet` + `LogicHasher.ComputeRowHashes` | Round-trip (write → read → exact entries with acceptances) + determinism + sorted-key pin; decline-on-garbage grid; schema 0.1 named apart; the rows hash moving for every declaration an edited row can judge and staying put on a logic-only edit; whole-file pins of the written baseline in the gate tests | `MutationRatchetTests`, `MutationGateTests` |
| Mutation results file (`.trulic/mutation-results.json`, read by the language server) | `MutationResults` | Golden (whole-file pin after one build: hashes, counts, each survivor's identity, verdict, witness, row, acceptance, and the severity and message of its `TRULIC3017`) | `MutationGateTests.TheBuildRecordsItsResults_ForTheEditor`, `MutationGateTests.AWithdrawnAcceptance_LeavesTheResults_AsAFreshMeasurementWould` |
| Equivalence verdict of a surviving variant (the witness input and the row that kills it) | `SmtEquivalenceProver` + `EquivalenceWitness` + `ConjectureSampler.EvaluateCall` | Exact whole-assessment pins: a disproof's witness and `== value` row, a check edit's `rejects` row, a check-bearing function decided under its checks (proved and disproved), a disproof over shape parameters spelled field by field, a row whose expected side runs an imported function, and each refusal's cause, a non-function subject named by its kind | `MutationProofAndEquivalenceTests` |
| Rendered value text (`.Text` / `TrulicText`) | `InvariantFormat.FormatValue` + `TrulicText` | **Derived** axis over the built-in unions, found through the `IBuiltInVariant` marker rather than a list of type names, crossed with an asserted whole-string rendering for every variant; the marker also moves `Result.ToString`, `Option.ToString`, `TrulicList`, `TrulicMap` and `TrulicRender.Describe`, so a fourth built-in union is covered on the day it is declared | `BuiltInVariantRenderingTests`, `ZoneSurfaceRefusalTests.TheRenderingOfAZone_IsLegalAndExecutes` |
| The set of names a module binds | `Binding.BoundNames` | Exact-set assertion over every binder kind in every position an emitter lowers — executable code, `verify` blocks, `example` values on both a shape and an entity, and a `@Tag(…)` argument — one distinctly-named binder each, so the failure names the position that dropped out | `BoundNamesTests` |
| The completeness of that set — every AST position an emitter lowers | `Binding.ExpressionRootEnumerator` + `Binding.CodeRootEnumerator` + `AstWalk` / `BoundSites` | **Derived** convergence gate: the lowered positions are computed from the emitters' IL (call graph to `ExpressionEmitter`'s lowering entry points, then the AST property getters those methods read, then the AST-returning helpers they delegate to) and differenced against what the binder's traversals live-read; the residual is an explicit, staleness-checked allow-list whose premise is itself asserted (`TagAttributes_AreEmittedOnlyForFieldsAndParameters`) | `BindingWalkConvergenceTests.EveryAstEdgeAnEmitterLowers_IsReachableFromTheBinderRoots` |
| The node kinds one emitter case co-lowers, crossed against what each analyzer classifies | `Trulic.Compiler.CodeGen`'s own IL + each `*Analyzer`'s own IL | **Derived** convergence gate, the sibling of the row above over the ANALYZERS rather than the binder: a class is the node kinds one dispatch method's cases reach one witness through, where the case is the blocks the type test DOMINATES, a witness is a helper whose signature admits an `AstNode`, and a nested type test is a constraint on the case rather than a second case. Crossed against the node kinds each analyzer type-tests, excluding the shared traversals and the binder's typer. Two goldens: the classes with their witnesses and the analyzers that reach each one, and a half-reached baseline asserted in BOTH directions against an issue per class, so a fix must delete its rows. A pass-through row lives in an exemption list instead, and each one is re-taken as a program that puts the analyzer's violation inside the member it does not classify. The claim is a NECESSARY condition on coverage and never a sufficient one — an analyzer can reach every member and still decide wrongly (#1000), and five Phase 2 defects were measured against it with none red | `CoLoweredKindConvergenceTests` |
| The classification of a scalar slot — what a name pair does at a position, by the route the value took | `TypeChecker` + `ExpressionTypes` + the emitters, measured end to end through `InvariantClassifier` | **Derived** grid over three axes, each read from its owner: the name pair from `CommonEmitter.HostMappedScalarNames`, the feed closed against `ExpressionTypes.DeclaredName`'s IL, the position closed against `NumericNarrowingAnalyzer`'s site walks and its `Surface` enum. The cell's property is its classification — `clean`, the exact Trulic code, or the exact sorted set of Roslyn codes — never a golden of the emitted text: a five-figure cell count crossed with whole-output pinning would multiply cells by text. The oracle is a rule whose FALLTHROUGH DIRECTION follows who owns the question — `clean` where Trulic refuses, the host's accepted set where Trulic asks nothing and only the per-family counts can see the population move — each rule carrying its issue number or reference section as data; route and position invariance are measured against the pipeline over a named sub-cube rather than derived, because a claim stated over the prediction alone compares a derivation with itself. One site the IL read cannot close is the transition-arrow half of `WalkStructureMembers`: it reaches its updates through typed properties and type-tests no node kind of its own, so it is held by a measured pin instead | `OperandTypeGridTests`, `OperandTypeGrid`, `OperandTypeGridTests.EachHalfOfTheStructureWalk_RefusesADivisionIntoAnIntegerField` |

## Golden size

A golden pins every character. It therefore pins facts nobody chose to pin. It
also grows with the grid that feeds it, because cells and text multiply. The
comparison-inverse grid reached 128,864 lines that way. The same coverage,
stated as derived rules over the same cells, cost 1,870 lines. It killed the
same mutants.

Measure before you keep a golden over about 500 lines. Render at the width the
golden pins. Then name the characters that only the golden pins. For the
comparison-inverse grid the answer was token spacing on one line in each cell,
and the snapshot corpus already caught that.

Regeneration is the failure signal. `UPDATE_GOLDENS=1` on a red golden accepts
whatever the code now prints. A golden a person cannot read in a diff gets
regenerated, not reviewed.

### Replaced

Two goldens went this way, and both took the measurement first.

`Formatting/Goldens/comparison-inverse-grid.txt` held 128,864 lines. It pinned
every character of 10,722 cells. Only its token spacing on one line in each cell
was unique, and the snapshot corpus already caught that.

`Formatting/Goldens/precedence-grid.txt` held 11,177 lines and was merged in
`e929053`. A survey recorded these facts about it: 0 of 2,585 cells add a
parenthesis, 0 round-trip failures, 92 removable parenthesis pairs, and a
failure message near 400 KB with no usable diff. The 92 removable pairs are the
debt the golden hid. `FormatterPrecedenceGridTests` now names each one by the
cell it lives in, so a pair that arrives, disappears or MOVES fails the gate.
Its failure prints the difference and not the set.

## Known gaps

The formatter's corpus reaches every AST node kind.
`FormatterNodeKindCoverageTests` keeps it there. A fixture does not reach every
OPTION of a kind. A modifier a declaration can carry, or a clause it can omit,
is pinned only where a fixture spells it. The layout axis is partial in the same
way. The round-trip crosses every indent style at a wide and a narrow width. A
break the printer takes at some third width is unpinned.

`trulic compile fix` is not idempotent across widths. A `with`, constructor or list
block that breaks gains a trailing comma. The parser reads that comma back as
the author's explicit request to break. A file formatted at a narrow width thus
keeps its broken blocks when it is formatted wide again. The program is the
same, and the layout moves one way only.

Idempotence at ONE width is gated over the corpus and over the parenthesis
grid's cells, not proved in general. A second pass differed from the first while
a comparison pattern's operand lost its parentheses. The corpus held no such
pattern.

The operand-type grid classifies its cells at the STATIC tier — analysis, then Roslyn. The proof tier is not crossed. A `where` filter IS lowered — `DocumentationMarkdownEmitter`, `DocumentationJsonEmitter` and `SmtEncoder` all consume `proof.Where` — but to consumers this classifier never compiles, so every one of its cells is clean here and that word means "not classified", not "accepted"; the grid records which of the three things each clean cell means rather than leaving them one token. What a mismatched pair does under SMT discharge or under the sampler is unmeasured. `OperandTypeGridTests.EveryClaimSurfaceTheSlotOwnerNames_IsCoveredOrStated` holds that statement against the owner's own surface list, including the half of `Surface.Proof` — a proof assertion row — that no position crosses; that half belongs to #853, which crosses the same route axis at the encoder tier, and neither tier covers the other. The runtime tier is unmeasured for the same reason: a verdict per cell needs an assembly per cell, and `OperandTypeGridTests.TheGrid_HasExactlyThesePerFamilyCounts` holds how many there are.

## What holds this file, and what does not

**Gated.** `OutputValidationInventoryTests` sweeps every type a shipping project
under `src/` declares whose name ends in one of the suffixes its own
`ProducerSuffixes` names. Each must be
named in the **Producer** cell of a row here, reached from the syntax tree of a
producer that is, or declined in the test's own list with the reason — and that
list's size asserts, so it cannot become the place inconvenient producers go.

Both sides ask for a relation and neither reads text. Named means named as a
row's producer, not mentioned in another row's prose. Reached means a call edge
or a construction, which is how one row covers "`CSharpEmitter` and member
emitters" collectively without eight rows that say nothing — every producer
relying on that arm is a `public static class`, so C# forbids holding one, and
every one is reached at a call. A `typeof` operand, a `nameof` argument and a
mention in a comment are none of those things.

Every row has to name at least one pin, so a surface cannot be listed as
validated by nothing, and no row may be shorter than the header, because every
cell here is read by position. Every test type named anywhere in this file,
outside a link to another repository, resolves to a type the projects compile
(`CitationIntegrityTests.EveryCitedTestTypeExists`). Extension and CI shell file references
resolve through `OutputValidationInventoryTests.EveryRow_NamesAPinThatResolves`;
`OutputValidationInventoryTests.PinResolution_RequiresEveryFileReferenceToNameAKnownTest`
checks accepted and rejected reference forms.

**Cited, not gated.** The strategies table and the golden-size rule point at
[Output validation](../agents/testing.md#output-validation), which owns them.

**Neither, and knowingly so.** These limits are stated rather than held, and
the first is the largest.

- *A row's stated strategy.* Nothing re-takes that the named test pins what the
  Strategy column says it pins. A row reading **Golden snapshot** whose test in
  fact asserts `Contains` is this file's own opening sentence, inverted, and it
  would read exactly like a correct row. Deriving it would mean classifying an
  assertion's strength from its source, which is the paraphrase problem in a
  second dialect.
- *The completeness of a row's pin list.* A row must name at least one test
  type, extension test file or CI shell contract file. C# references resolve to
  types, not methods; file references resolve to files, not declarations or execution.
  Nothing asks whether a row names every test that pins its surface. A row
  naming half of a class's gates reads exactly like one naming all of them.
- *"Output surface" as a population.* That suffix list is the one
  judgement left in the sweep. Nothing anywhere owns the question "which types
  produce output", so the list cannot be derived and a longer one would still be
  a guess — the lexer's token stream, the parser's AST and the rendered CLI help
  are all rows here and none of their producers is named for what it does. What
  the judgement is not allowed to do is hide a member: every type matching any
  suffix on it must be named, reached or declined with a reason, so a producer
  added under one of those names fails rather than disappearing. Two suffixes
  and no such requirement is what let `WitnessPrettyPrinter` and
  `ExecutionTraceRenderer` ship with no row at all.

CI telemetry output uses `.github/ci/test-summary.ps1` to check complete JSON,
Markdown and job summaries through the actual pruning script. Independent
resource and pair fixtures run under `test-resource-summary.ps1` and
`test-coverage-pair.sh`; both form part of `workflow-gates`.
