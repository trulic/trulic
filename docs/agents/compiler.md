# Compiler implementation guide

Read this before changing compiler semantics, language constructs, dogfooded modules, or build and analyzer configuration. General rules remain in [AGENTS.md](../../AGENTS.md). Paths in code spans are relative to the repository root.

## Compiler

- The projects in `src/` and their target frameworks are listed under [Repository Structure](../../CONTRIBUTING.md#repository-structure). `Trulic.Compiler`, `Trulic.Runtime`, `Trulic.SourceGenerator` and `Trulic.Analyzers` target netstandard2.0 for source generator compatibility; the others target net11.0 via `src/Directory.Build.props`.
- The pipeline is lossless CST → typed IR → core IR → C#; [architecture](../architecture.md) describes each stage.
- Inside `Trulic.Compiler`, `Analysis/`, `Hir/`, `CoreIr/` and `Docs/` never reference `CodeGen/`. A fact that both a rule and the emitter need lives in a shared folder instead: `Naming/` holds how generated C# spells names and types (emitted type names, reserved members, host type mapping), and `Lowering/` holds decisions about the lowered form (fall-off points, entry re-checks, the members a function, a `transitions` block or a manifest lowers to, branch sites, `GuardLeaves`). `Analysis/`, `Docs/` and `CodeGen/` all read them, and they in turn read `Analysis/` for the semantics they decide from; only `CodeGen/` writes C#.
- The lossless CST (`Syntax/Tree/` + `Syntax/Views/`, wrapped by `ParsedModule`) holds written syntax and spans only. Semantic decisions live in `Hir/`: passes read the CST views and their typing, and leave the tree as written.
- `Hir/` holds the typed IR: immutable `BoundModule`, `BoundDecl`, `BoundExpr`, `BoundStmt` and `BoundPattern` records that `HirBinder` binds from `ParsedModule`. Domain constructs (`match` and its decision tables, `transitions`, `check`, `with`, `verify`, `forall`, `example`, tags, doc comments) stay nodes. `SemanticAnalyzer` binds the IR once per run and exposes it as `AnalysisResult.Hir`.
- `Docs/`, `Trulic.Lsp` and `Trulic.Verification` read `BoundModule`, plus CST views where they need written spelling. `BoundFacts`, `HirReader` and `ModuleAnalysis.Build` belong to the binder. Where a decision depends on how a construct is written, read the node's written-form accessors (`FormName`, `WrittenName`, `WrittenPath`, …).
- A synthesized bound node (`BoundNode.Synthesized`) stands for nothing an author wrote: its `Syntax` is `Synthesis.NoSyntax`, and every `BoundModule` read at it gives nothing.
- `CoreIr/` holds the core IR that `CoreLowerer.Lower` builds from a `BoundModule`: domain constructs become explicit decisions, state machines and record updates over uniquely named `CoreLocal`s. `CoreWalk` is its one traversal. Every value of an analysis-clean module lowers to a typed node, none to `CoreUnresolved`.
- Emitters write every value from the core IR, using `CodeGen/IndentedCodeWriter` and `CodeGen/CoreEmitContext`, and read each declaration as a `Bound*` record. An emitter called on its own lowers its module through `CodeGenSession.ForModule`.
- `LogicHasher` has one explicit case per node kind and throws `LogicHasher.UnformedNodeException` on an unhandled kind.

## Expression binder (single owner of scope/typing/traversal)

- Expression-level semantics live in `src/Trulic.Compiler/Analysis/` and `src/Trulic.Compiler/Hir/`, and downstream code (verification generators, LSP features) consumes them:
  - `ModuleAnalysis` — name and type resolution over the import closure; `ModuleVisibility` — the module set, the declarations each module sees, and which functions emit events
  - `Hir/HirTyping` and `Hir/BoundFacts` — the typing pass and its facts (each node's type, slot conversion, resolution, verify-row slots). Only `HirTyping` writes facts; `ModuleAnalysis.Facts` types each module of a `ModuleAnalysisSet` once
  - `Hir/HirReader` — the scope and guard-threading walk and expression type synthesis; a pass outside the typing reads a typed module through `HirReader.After`
  - `Binding/CodeRootEnumerator` — every executable code root and its entry preconditions; see [Outcome owners and entry domains](../language-reference.md#outcome-owners-and-entry-domains)
  - `Binding/ExpressionRootEnumerator` — every expression a module carries: the code roots plus `verify` rows, `example` values and `@Tag(…)` arguments. `EmittedRoots` is that set without the `verify … forall` rows
  - Shared walks in `Binding/`: `ResultFlow`, `ConversionLattice`, `LiteralShapes`, `WrittenOwners`, `WholeNumberConstants`, `ListBuilders`, `FreeIdentifiers`, `BoundNames` (over-approximate), `SelfFieldReads`, `SubjectMemberBindings`, `PatternPositions`
- **A dotted name is a member path exactly when its head is a value.** For import-qualifier stripping, ask `Binding/BoundNames` and leave the path unchanged on a collision. The typed scope omits lambda parameters and arm bindings whose payload type cannot resolve, so segment shape and `BoundSite.Scope` cannot decide it.
- **Choose a binding source by what its decline returns.** `BoundNames` over-approximates and suits qualifier stripping; call-edge inference needs the scope-threaded sites of `HirReader` and `BoundModule.SitesIn`.
- **Determine positively, or decline with nothing.** A declared type or other fallback is still a positive claim. An analyzer that cannot type its subject skips the check, documents the gap, and asserts it with a test.
- **VC roots are not emitted roots.** Use `ExpressionRootEnumerator` for emit-time consumers, and `ExpressionRootEnumerator.EmittedRoots` for a diagnostic that replaces a Roslyn error or a run-time throw over lowered text. Use `CodeRootEnumerator` for verification obligations; widening it moves VC enumeration and therefore proof and trace fingerprints.
- **A pattern is a binder, not a call site.** `SyntaxWalk.Children` and `HirWalk.Children` include pattern positions. Consumers of evaluated code use `EvaluatedChildren`; type-slot consumers read patterns through `Binding/PatternPositions`, which resolves each slot from the subject type. When replacing a traversal, test both newly included and excluded positions.
- **A call head is a spelling, not a call ([ADR-0030](../adr/0030-a-call-head-is-a-spelling-not-a-call.md)).** Resolve the declaration in the consuming module and for the specific syntax form. `ImportBindings.QualifiersOf`, selective imports, and `VariantDomains.TypeDeclaringModule` own resolution. Use `ModuleAnalysis.CallParameterSlots` for calls and `Binding/PatternPositions` for patterns.
- Adding a syntax construct requires cases in `SyntaxViews.Create`, `SyntaxWalk.Children` (and `EvaluatedChildren` / `PatternChildren` as appropriate), `HirReader.Visit`, `HirBinder`, and `LogicHasher`; adding a Typed IR node kind requires cases in `HirWalk.Children` (and `EvaluatedChildren` as appropriate) and the typed form of `LogicHasher`; a new declaration kind carrying a specification block also needs a case in `ExpressionRootEnumerator.SpecificationRoots`. Put construct-specific traversal, scoping, and typing in the binder so every consumer inherits the fix.
- **Before widening a syntactic classifier, enumerate what else has that shape.** Test constructs that share the syntax but require different semantics.

## Parser

- Hand-written recursive-descent parser in `src/Trulic.Compiler/Syntax/Parsing/`: `Parser.cs` (core: cursor, errors, recovery, speculation) plus `Parser.Expressions.cs`, `Parser.Statements.cs`, `Parser.Declarations.cs` partials and `Suggestions.cs` (keyword typo suggestions); operates on `Token` streams produced by the Lexer (not raw chars)
- `TrulicParser` is the public facade: module entry points return `ParsedModule` (backed by `SyntaxTree`), and single-construct entry points return `SyntaxView` subclasses.
- Error handling: `Expect(...)` records a construct-aware diagnostic (message names the construct and the offending token; `Label`/`Help`/`Expected`/`Found` enrichment) and throws the shared `ParseFailureException`, which unwinds to the nearest recovery loop — declaration, shape-member, or statement level — where the parser synchronizes and continues, so one parse reports every independent error
- A line break has one of two meanings, set by the `NewlineMode` scope around a production ([ADR-0056](../adr/0056-statement-and-item-list-separators.md)). In a braced item list (match arms, table rows, field lists) it separates items; that is the default. Inside a statement and inside `( … )` or `[ … ]` it is whitespace. A production that opens a new region sets the mode with `using (Newlines(...))`.
- Speculation (`Speculate(...)`: position save/restore with diagnostics suppressed) is used only where the grammar is genuinely ambiguous: generic args vs less-than, constructor braces vs block braces
- The parser builds only the lossless CST (`Syntax/Tree/`): each production opens a node with `Node(SyntaxKind.…)` or wraps what it parsed with `OpenAt(checkpoint, …)`, and `Advance` records every token it passes. Rewind with `Mark`/`Reset` and recover with `Recover`, so the recorded events hold each token once. Trivia is assigned after the parse.
- `Syntax/Views/` holds a typed view of each construct kind: `SyntaxView.Of(node)` gives, for example, a `BinaryExpressionSyntax` with `Left`, `Operator` and `Right`. A view looks through parentheses and exposes what was written. On a tree with parse errors, an accessor returns null for a missing part. Key lookups on the canonical `SyntaxNode` (`view.Node`). A new construct kind gets a view in `SyntaxViews.Create`; `SyntaxViewTests` verifies views over the corpus.
- `SourceModule` (`Syntax/SourceModule.cs`) is a module that parsed without errors: its name, imports, `ImplPaths`, path, text, `SyntaxTree` (`Tree`), and `ParsedModule` (`Module`) from one parse, with reference identity. Stages that pass, store, compare, or name modules (such as the editor's workspace, live verification, and `IncrementalDriver`) take `SourceModule`.
- `SyntaxSpelling.Spell` is the single canonical printer over CST nodes/views: it spells an expression, pattern, field item, `is { … }` expectation item, type, or tag into canonical one-line syntax for diagnostics, hovers, and docs. `SyntaxSpellingTests` checks canonical spelling over the corpus.
- Rendered parser messages are snapshot-locked (`src/Trulic.Compiler.Tests/Diagnostics/MessageSnapshots/` and `samples/bad/expected/`); intentional message changes are accepted by re-running tests with `UPDATE_GOLDENS=1`
- Profile before optimizing the parser.

## Formatter

- `Formatter.Format` formats a module from its lossless `SyntaxTree` (`Formatting/TreeDocBuilder*.cs`), reading each comment from the trivia of the token that holds it. A `///` comment is a token of the declaration that it describes. The builder marks each comment it writes; a comment it does not write, `///` or other, stops the format with TRULIC9002. The formatter then parses its output and formats it again: a comment out of order, or an output that the second format changes, also stops the format with TRULIC9002 ([ADR-0059](../adr/0059-formatter-checks-comment-order.md)).
- An own-line comment goes before the next member, clause or list item the builder visits after it. A comment after code stays at the end of its line of code; when that line joins others, it goes at the end of the member that asks for its line. A comment with line breaks keeps its own bytes.
- `Formatter.Format(SyntaxTree)` formats a tree a caller has parsed already, so the formatter does not parse the source again. It parses only its own output, for the check of ADR-0059.
- A fragment that code writes or quotes, such as a new `check` condition or a suggested verify row, goes through `Formatter.FormatExpression(string)`, `FormatVerifyRow(string, …)` and their peers, so a fragment and a module share one layout. A list in a fragment takes neither its author's line breaks nor its comments, because a fragment is often quoted on one line.
- A code action that changes a module edits the source text and then formats the edited text.

## Source edits

- A code fix, a quick fix and a refactoring find the text they change through the lossless tree (`Syntax/Tree/`): `SyntaxTree.FindToken` and `SyntaxTree.FindNode` map a `SourceLocation` to a token or node; pass `kind` to `FindNode` when nested constructs start at the same token.
- A fix writes `TextChange` records and applies them with `TextChange.Apply`. `SyntaxEdits` makes the common shapes (remove a node with its line, add a line before or after a node, replace a token) and keeps every comment: a helper that would change a line holding a comment refuses with null.
- Parse each source version once and give the tree to each planner (`RowSuggestion.Plan`, `DeadOutcomeRemoval.Plan`, `MissingImportRewriter.Plan`).
- An LSP request reads one `DocumentSnapshot` (`TrulicWorkspace.Snapshot`) for every step, and an edit it plans carries the snapshot's document version, so a client whose document has moved on refuses it. Format Document is the exception: it needs no analysis, so it formats the client's latest text (`TrulicWorkspace.Latest`) before the delayed analysis reads it, and drops its edit when that text changes while it formats. `DocumentSnapshot.Declaring` finds a symbol's declaring module by identity.
- `LineMap` maps offsets to lines and columns with the lexer's line breaks. `LspTextEdits` turns a `TextChange` into an LSP edit.
- `Trulic.Lsp` reads typed views (`Syntax/Views/`, `ModuleSyntax.Of(tree)`) and `BoundModule`. Symbol-table facts come from `SymbolEntry` members (`IsBuiltIn`, `Location`, `IsEnum`, `CaseNames`, …).

## Mutation variants

- A mutation variant is an edit of the module's text (ADR-0051): `MutationVariantGenerator.Generate` takes the module's `SourceModule`, and each variant carries a `MutationTextEdit` with its `TextChange` records and the part it edits (`Body`, `Check` or `Transitions`). Site identities and variant order come from the analysis, so the mutation baseline stays stable; without the text, `Generate` lists identities only (`MutationVariant.Unwritten`).
- `MutationSource` writes each edit so it parses as the program its label names, adding the parentheses and spaces that keep grouping and tokens intact. `MutationTextEdit` compares the edited parse with `Intended` through `AstShape.BoundDifference` and fails the build on a misparse. `MutationTextEditTests` checks every variant over the corpus.
- Variant text parses by grammar alone (`TrulicParser.TryParseByGrammar`). Put a new parser authoring rule behind `_authoringRules` when a mutation operator can write its form.

## Dogfooding

- Pure decision logic — enum-to-enum mappings, decision tables, precedence folds, classification rules — belongs in a `.trulic` module compiled in via the source generator, with thin C# adapters at the seam. `src/Trulic.Verification.Execution/VerificationPolicy.trulic` + `VerificationStatePolicy.cs` show the pattern. Hot-path vocabulary like the lexer keyword table stays C#.
- **Take the syntax from the language guide**, as an author does. The rule and each expected result come from their own source, never from the guide. This applies to a dogfooded module, an example and a test fixture. Run `dotnet run --project src/Trulic.Cli -c Release -- guide`, and read `traps` and the topics that fit before you write. When a topic does not answer your question, or the build refuses what it says, an author meets the same gap. Correct the topic and its test source in the same PR. Follow the [topic budget](../adr/0115-the-language-guide-ships-in-the-cli.md) and keep the [language reference](../language-reference.md) complete.
- Downstream projects import `src/Trulic.SourceGenerator/build/Trulic.SourceGenerator.props` (ADR-0050). For a package with a public API file, use [private declarations](../adr/0138-private-declarations-at-the-host-boundary.md) and keep the compiler and generator references private.
- After a change to a compiler policy or its emitted C#, run [`eng/update-bootstrap.sh`](../../CONTRIBUTING.md#update-the-compiler-snapshot). It refreshes the stage-0 snapshot under `src/Trulic.Compiler/Generated/` ([ADR-0018](../adr/0018-bootstrap-via-checked-in-snapshot.md)), checks the workspace and updates the guide and mutation baselines. Compiler-internal modules use no `Date`/`Time` fields (netstandard2.0).
- The root `trulic.json` is a workspace (ADR-0050): each dogfooded `src/` project, `examples/`, `stdlib/` and `patterns/` is a member with its own `trulic.json`. A `src/` member's `references` match its `<ProjectReference>` items to other members (TRULIC4020). A `.trulic` file under the root and in no member is TRULIC4019 unless an `exclude` glob drops it; a glob that matches no file is TRULIC4010.
- Every outcome of a dogfooded module's bodies is taken by a verify row, a proof or a sample (TRULIC3005). Its files stay under the formatting and Trulic-coverage gates, and its rendered docs are committed under `docs/generated/`.
- Dogfooded modules are mutation-gated: the `trulic` job in `dotnet-tests.yml` runs `trulic compile --update-baseline` and fails on a survivor (TRULIC3017) or a stale committed baseline. Committed counts are ratchet expectations (ADR-0044); the [evidence rule](../language-reference.md#612-mutation-analysis) applies. Add the row a Z3-disproved survivor names. After a logic or row change, [regenerate the guide and baselines](../../CONTRIBUTING.md#regenerating-generated-docs) and commit both.

## Build configuration & analyzers

- `src/Directory.Build.props`, `src/Directory.Build.targets` and `.editorconfig` set the analyzer baseline (`AnalysisLevel=latest-recommended`), the test and benchmark opt-outs, and the extra rules; each setting carries its reason in a comment. `TreatWarningsAsErrors` is on, so a new analyzer finding fails the build; NuGet audit codes NU1901–NU1904 stay warnings.
- NuGet versions are centrally managed in `src/Directory.Packages.props` (`ManagePackageVersionsCentrally`); reference packages without a `Version` attribute. The SDK is pinned in `global.json`.

### Diagnostic codes

- Allocate diagnostic codes **after the final rebase** and check `src/Trulic.Compiler/Diagnostics/DiagnosticCodes.cs` for duplicates. Codes marked spare stay spare.
- `DiagnosticCodes.Snapshot.txt` and `docs/diagnostic-codes.md` are **generated**: regenerate them with `UPDATE_GOLDENS=1`, including to resolve a rebase conflict (`ReferenceDoc_MatchesCommittedList` checks them). The table is `| Code | Name |`; explain a refused operation in `docs/language-reference.md`, naming the code inline.
- Allocate ADR numbers **after the final rebase**: take the next free number and keep merged ADR numbers.
- Band membership is by numeric **range** in `ConfigSeverityPolicy.trulic`; only the overridable band-2 codes are named.

### Analyzer suppressions

- Suppress a rule for a project in `.editorconfig`, scoped by path, with the reason in a comment beside it. Suppress a single site with `[SuppressMessage]` and a `Justification`, so the reason travels with the code.

SDK and runtime upgrades must run the [numeric build/runtime matrix](../testing/numeric-runtime-upgrade.md), including older-target constant folding and observed runtime identity, before retargeting.
