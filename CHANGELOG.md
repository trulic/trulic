# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Fixed

- A `table` row after the row that closes the table, in a `verify` row of a function, is now `TRULIC2013`, as it is in the function body. The row never ran and had no warning (#1518). See [§3.15.12](docs/language-reference.md#31512-patterns-are-checked-against-their-position).
- **A rejection a function only hands on from a call asks for that function's own row (#1518).** With `F` declaring `rejects E` and returning `C(n)`, where only `C` checks for `E.Low`, `vc.reject.F.Low` said `Low` is never produced by `F` (no construction site). It still fails until a passing verify row of `F` rejects `E.Low`, and now says so: ``declared rejection variant `Low` has no construction site in `F`, and no passing verify row of `F` rejects `E.Low`; a function `F` calls declares it``. A row of `C` does not count for `F`. A call that no execution reaches by the literal rules (a branch a literal condition never takes, a `check true`, code after a `return` or `reject`) keeps the old result. See [§6.6.3](docs/language-reference.md#663-verification-rules-and-diagnostics).
- In the editor, a function's check or verify row that names an error case behind an import qualifier, such as `L.E.Low`, and a verify row's bare `Low` that the function's `rejects` clause selects, now reach that case. Go to definition, find references and rename include them, as for `E.Low` (#1518).
- In the editor, a bare case of the success type in a handling form, such as `Empty =>` over a call that returns `Status` and can reject, now reaches `Status.Empty`: go to definition, find references and rename include the arm, as for `Status.Empty =>` (#1518).
- **An unknown qualifier in a `rejects` clause is `TRULIC2001`, as at a check (#1518).** Under `import P.Lib as L`, `rejects Z.E` was `TRULIC2171` ("'Z' is not an error type or a type with checks…"), while `check n > 0 rejects Z.E.Low` was `TRULIC2001`. The clause now reports `TRULIC2001` at the channel and names the owner: `Function 'F' rejects 'Z.E', but 'Z' is not a declared error type.` `rejects Z.E.Low` is the same. A name that starts with a module qualifier or a type keeps its code: `rejects L.Ee` and `rejects Integer.Low` stay `TRULIC2171`. See [§4.2](docs/language-reference.md#42-signature--return-types).
- A recursive generic type such as `Node<T>` with `Left: Option<Node<Wrap<T>>>` now reports `TRULIC2193` at each growing field or case (#1576). See [§3.9.5](docs/language-reference.md#395-user-defined-generic-envelopes).
- Calls reach a public type or function beside a private namesake in the same imported module. Public signatures can use a public type beside a private function of the same name (#1516).
- **An equality of stored `Result` values of a shape and its trait is refused in analysis (#1583).** With `shape Bill : Totalled`, `a == b` over a `Result<Bill, String>` and a `Result<Totalled, String>` passed analysis and stopped in the host (`TRULIC0001`). It is now `TRULIC2147` at the operand that holds the trait, in either arm and either order, also with a `List`, `Map` or `Option` in an arm or around the `Result`, as a `List`, `Map` or `Option` of the pair already was. Each other part must compare from the shape's operand toward the trait's, as a `Card` arm beside a `Choice` arm does. See [§3.5.3](docs/language-reference.md#353-cases-named-by-a-type).

## [0.3.0] - 2026-12-06

Correctness checkpoint before the public preview: strong type inference,
one spelling per built-in, sound string ordering and temporal types, source
coverage and mutation evidence in the build and the editor, and the
wrong-verdict, silent-violation and uncompilable-C# defects found on the
release candidate fixed with regression checks.

> **Preview status:** the 0.x line still permits breaking changes to the
> generated C# ABI, the `Trulic.Runtime` ABI, and the `trulic.json` schema
> without a migration path.

### Added

- **The editor shows current rows-only mutation evidence after unsaved edits (#1463, ADR-0046).** After an idle delay following an edit, the language server reuses its warm incremental driver (zero second baseline compile) and `.trulic/mutation-cache/` to run rows-only mutation checks for invalidated declarations — including cross-file caller rows and host C# scopes stamped by content SHA-256. Hover shows `mutation pending`, `mutation checking (rows only)`, `mutation current (rows only): …` (counting unseparated variants as `not told apart by rows`), or `mutation unavailable (<reason>)` for closure errors, failing own rows, `module_names: folders`, missing system root, or a failed live check. Build results in `.trulic/mutation-results.json` outrank live evidence for identical hashes, and only `trulic compile` runs proof/equivalence tiers, publishes `TRULIC3017`, offers **Add verify row**, or writes `.trulic/mutation-results.json` and `mutation-baseline.json`. Policy lives in `MutationFeedbackPolicy.trulic` (`LiveMutationPolicyTests`, `LiveMutationConcurrencyTests`, `LiveMutationFeedbackTests`, `WarmBaselineReuseTests`). §6.12.

- **A type case can use its union's parser for a type parameter (#1520).** `Box<T>(Wrap<T>)` passes its boundary parser for `T` into `Wrap<T>`. A generic argument without an element parser still gets `TRULIC2052`. See [§3.5.3](docs/language-reference.md#353-cases-named-by-a-type).

- **Day shifts and fixed-zone conversions need no `rejects` clause (#863).** The compiler rejects handling arms for impossible kinds. TRULIC3003 becomes an error by default, with editor fixes for dead kinds in function clauses. [ADR-0045](docs/adr/0045-temporal-rejection-kinds-follow-the-argument.md)

- **An unimported name says which module declares it, and `trulic compile fix` adds the import (#1365).** Where `R.C` declares `shape Line` and `R.E` writes `pure Uses(l: Line)` with no import of it, the error is ``TRULIC2001 Type 'Line' is not defined in this module; `R.C` declares it: add `import R.C { Line }` ``, at each place the name is written. Before, it was `did you mean 'Time'?`, and a member read through the type was a second error (`TRULIC2123`). A function is `TRULIC2002` (`Function 'Double' …`), and a union's case `TRULIC2002` (`Qualified name 'Color.Red' …`), in a value and in a `match` arm. Where the module already imports `R.C` with a list, the message and the fix add the name to that list. `trulic compile fix` writes the import and the editor offers it as a quick fix, by one plan (`UnimportedNameTests`, `CompileFixCommandTests.Fix_AddsTheImportOfTheOneModuleThatDeclaresTheName`, `MissingImportQuickFixTests`). A name that several modules declare lists them and gets no fix. A private declaration is not offered. A module that imports this one is named, with the note that an import would be a cycle, and gets no fix; when two modules each lack a name of the other, the fix adds one import and never writes a cycle. A name no module declares keeps its edit-distance suggestion. A construction of the missing type is now reported too. A member read through the missing name (a call of an unimported function, a `let` over one, a field this module writes with an unimported type) no longer adds `TRULIC2123` or `TRULIC2157`, while a misspelt member of a `List<Line>` value is still reported, and a row input whose parameter's type names nothing no longer adds `TRULIC2157`. Language reference §2.

- **`trulic compile` shows the progress of its mutation step.** The step prints its plan (`Mutation: measuring 280 variant(s) in 12 declaration(s), reusing 900 from 30 unchanged declaration(s).`). A terminal gets a live display of each phase with the killed, survived and equivalent counts. A log gets a line when a phase passes into a new tenth and after 30 seconds without one. `--verbose` prints survivors as they are found, then the phase times and the slowest declarations. The first Ctrl+C cancels the build, prints what the step assessed, and exits 130; the outcome cache keeps the finished variant runs it can key for the next build. In GitHub Actions the step folds into a log group, the job summary gets the verdict table, and each diagnostic is also an annotation at its source line. The language server shows a running build's progress and says `mutation measuring now` on hover. §6.12.

- **C# warns when a call discards a Trulic outcome (#1426).** TRULICA002 covers `Result<T, E>`, `DomainOutcome<T>`, `ParseResult<T>`, `Option<T>`, and direct calls to generated alias validators. Write `_ = ...` to discard the result explicitly. Set `dotnet_diagnostic.TRULICA002.severity` in `.editorconfig` to change the severity.

- **`else if` parses in statements and expressions (#1361).** The formatter keeps both `else if` and `else { if … }` as written. See [§4.2.1](docs/language-reference.md#421-conditional-statements-and-expressions).
- **BREAKING: An `is { … }` item reads its subject's built-in members as fields, everywhere in the item (#1353).** Over `type Name: String`, `() is { Length: >= 2 }`, `!(Length >= 3)` and `2 <= Length` read the length of the name, as `Length: 2` does; before, each was `TRULIC2002`. A bare name resolves to an inner binder, then a declared field, then a member the value carries with no argument (`Length`, `Distinct`, `Year`, `Keys`, an alias's `Value`), then module scope. A member can be a call's receiver (`Length.Above(1)`), and a call such as `Year(1000)` still calls the function. Breaking: a shape, an entity or a trait has no implicit `Text`, so `is { Text: "x" }` over a record without a `Text` field is `TRULIC2010`. Where a bare name is both a member and a case of the union its slot asks for, the slot decides (§3.5.1); where both fit, it is the new error `TRULIC2187`, which names the qualified case to write. A comparison that reads the same member on both sides (`Text: == Text`) is the new error `TRULIC2188`. Renaming a field from a chain item (`Price: > 0`) now edits the name, not the operator after it, and covers `Value.Price` over an alias of a record. §6.3.1.
- **A type alias's `verify` header takes `fulfills`, and the Requirements Coverage page shows each block's outcome.** `verify "Positive weight" fulfills("SPEC-105") {` on a `type` alias no longer fails analysis (`TRULIC2004`); `forall` on an alias block stays refused. The link is checked against the trackers (`TRULIC4007`), listed on the module page, and anchored on `REQUIREMENTS.md` as `verification on type \`WeightKg\``; `docs.json` (schema 0.35) names the alias in the anchor's new `typeAlias`. Every verification anchor now carries its block's outcome: `REQUIREMENTS.md` ends the line with it (`— verified`) and `docs.json` writes it as the anchor's `status`. On the HTML page the requirement filter keeps a type alias apart from a function of the same name.
- **The mutation step edits a branch choice, a Boolean result, a sign and an `Integer` product (#1374).** `if (loyal) { … } else { … }` derives `if (!loyal)` when the condition holds no comparison, connective or negation (`ConditionNegation`, #1371). A written `true` or `false` flips in a `return`, a `let`, an argument, a field or a match arm result, as it does in a table cell (#1039). `-amount` becomes `amount`, and a negative literal is not edited (#1372). An `Integer` `quantity * packs` becomes `quantity + packs`; a `Decimal` `*` keeps its swap to `/` (#1373). A `check` or `with` value that writes `self.Balance` now derives every edit that `Balance` derives. Quoted code keeps the parentheses of a nested sign or negation (`-(-x)`, `!(!flag)`), the only spelling that parses. Catalog 8 re-measures every declaration once; add a row for each new survivor. §6.12, ADR-0019.
- **A check must need each operand (#1051).** `CheckOperandDrop` removes each `&&` or `||` operand, and replaces a sole predicate with `true`. For example, `value >= 0.0 && value <= 1.0` must have a row that notices each bound. Add a row that pins the intended outcome, or delete the operand when whole-subject sampling finds the same behavior. Guidance names the variant's replayed outcome as display text from schema 0.36 evidence. When no valid row can express the compared input, it asks for a row that pins the intended outcome. Mutation catalog 7 re-measures every declaration once.

- **The run checks every answer Z3 gives (#1049).** A `forall` claim Z3 proves is sampled, and a claim Z3 fails has its counterexample run through the sampler's interpreter, in `trulic compile` and in the editor. When the run contradicts Z3, the run wins: a proven claim that a sample falsifies is `failed` with that case, and a counterexample that holds when run leaves the claim `unverified` (reason `ToolchainDisagreement`). Both report `TRULIC3024`, a locked error that blames the toolchain (`ClaimCrossCheckTests`). When no sample reaches a proven claim's domain, Z3 gives one input in the domain and the interpreter runs it. When Z3 finds that the domain is empty, even over a binding the sampler cannot draw (a raw `String`), the claim holds vacuously and the build reports `TRULIC3025`, an error `trulic.json` can lower. This check always runs and replaces the empty-domain report of the opt-in `TRULIC3018` (`CompileCommandTests.VacuousForallClaim_FailsTheBuild_WithTrulic3025`). A passing claim the run could not check prints `not cross-checked:` with the reason, and the build counts the answers the run confirmed. The verification result records `CrossCheck` (schema 0.13), and the proof cache keeps it, so an unchanged claim is not sampled again. The mutation equivalence check gets the same checks: a variant Z3 proves equivalent is sampled, and the baseline keeps the samples; a variant Z3 tells apart is run at Z3's input; a contradiction is a survivor with `TRULIC3024` (`EquivalenceCrossCheckTests`, `MutationGateTests.ADisputedVariant_FailsTheBuild_WithTrulic3024_ThoughTrulic3017IsOff`). `mutation-baseline.json` moves to `"Catalog": 3`: every build re-measures every declaration until `trulic compile --update-baseline` records catalog 3, so the stored Z3 verdicts get these checks. A seeded encoder fault (`*` encoded as `+`) shows each disagreement. `src/Trulic.Verification.Tests/Smt/CrossCheckProbes/` holds a starting set of probe claims (`Integer` arithmetic, `Decimal` comparison, `Boolean` logic, checks and rejections, an alias domain, calls), and a change that teaches the encoder a construct adds one (`CrossCheckProbeTests`). §6.9.7.
- **`String` has `Trim`, `replace` and `equalsIgnoringCase`, and a `List<String>` has `join` (#792).** `s.Trim` removes the 25 Unicode `White_Space` code points at both ends, from a set the language states rather than the host. `s.replace(old, new)` replaces every ordinal occurrence from left to right, and an empty `old` returns `s` unchanged. `["", "b"].join("|")` is `"|b"`; another element type is `TRULIC2120`, and the message names `map(e => e.Text)`. `a.equalsIgnoringCase(b)` is `a.toUpper(Locale.Invariant) == b.toUpper(Locale.Invariant)`: a case mapping, so `ß` does not equal `SS` and the final sigma `ς` equals `σ` (§3.1.2, ADR-0026). The proof tier refuses all four by name. `[].join("|")` is `""`. An unknown `Replace` (ordinal), `Join` (with a separator), `EqualsIgnoreCase` or `Equals(…, StringComparison.OrdinalIgnoreCase)` call names its Trulic member; a case-insensitive `Replace` and the relational `Join` name none. `s.Trim()` is `TRULIC2175`. The mutation step replaces `a.equalsIgnoringCase(b)` with `a == b` and reverses the parts of a `join`, and editor completion offers every member a built-in receiver carries, `toLower` and `contains` included. The table that maps a .NET or LINQ name to its Trulic member moved into `IntrinsicCallPolicy.trulic`.

- **A collection example, and two suggestions for LINQ-shaped collection code (#745).** `examples/CourierDispatch.trulic` takes the nearest courier with `filter` and `min`, the first free one in queue order with `filter` and `Head`, each matched as an `Option`, and the room left in a van with a curried `fold`, and uses `map`, `any`, `all`, `count(p)` and `.Length`. §3.12 says when to reach for `Head`, `min`, `get(i)` or `[i]`. `xs.filter(p)[0]` is `TRULIC6007`, which names `.Head`, and `xs.filter(p).Length` is `TRULIC6008`, which names `.count(p)`. Each fires only where `filter` resolved to the intrinsic on a `List` or a `Map`, and never in a `verify` or `forall` row. Both are `info` by default; `trulic.json` can silence them or raise them to `error`, which fails the build.

- **BREAKING: Exact Rational arithmetic and explicit bounded storage.** Division and arithmetic involving Decimal or Rational produce Rational. Integer-only arithmetic stays checked. Fractional literals default to Rational. Quantization retains Rational, including an unchanged grid point and precision zero; use `.toDecimalExact()` or `.toIntegerExact()` for bounded storage. See [the numeric contract](docs/language-reference.md#48-arithmetic-division-and-rounding) and [ADR-0044](docs/adr/0044-exact-rational-arithmetic.md).
- **Exact Rational host and verification paths.** Decimal input preserves its supplied bits; direct float/double input is rejected. Rational JSON uses canonical fraction strings, such as `"1/3"` or `"2"`. Witnesses replay exact values, algebraic-only models remain unsupported evidence, and changed numeric producers expire cached proof and mutation measurements. A resource stop while the run judges Z3's input, or in the outcome query of a proven claim, credits no outcome and is not cached; a proof stays proven with the reason (`ClaimCrossCheckTests`).

Earlier numeric entries record intermediate behavior. [ADR-0044](docs/adr/0044-exact-rational-arithmetic.md) supersedes their Decimal arithmetic, rounding-result, proof-refusal and conversion rules.

- **Verify rows accept exact parameter labels and advise ambiguous positional inputs (#748).** A function row can reorder inputs as `cost: 600.0, revenue: 1000.0`. Positional inputs must precede labels, and each parameter must appear exactly once. `TRULIC6006` advises labels when two positional inputs have the same exact declared type. `trulic compile fix` labels the ambiguous suffix, and the diagnostic accepts `info`, `none`, or `error` severity overrides.

- **BREAKING: Capability labels use their exact declared spelling (#1305).** Write `Moment:`, `CauseId:`, and `Collation:` in verify rows. Run `trulic compile fix` to migrate old lowercase or mixed-case labels.

- **`TRULIC2184` and fixes for an omitted `forall` binding (#1310).** `trulic compile fix` and the editor append every missing name in parameter order.
- **`TRULIC3005` names the row that takes the outcome, and `trulic compile fix` adds it (#1276).** Z3 is asked for inputs that reach the untaken outcome, small ones first, and the message names the row they make with `___` as its expected value: ``Sign: then branch of `if (n < 0)` (line 8) is reached by no verify row. The inputs (n = -1000) reach it: `trulic compile fix` adds the row `(-1000) == ___`, and the expected value is yours to state`` (`RowSuggestionTests.AnUntakenOutcome_NamesTheRowZ3sInputsMake_WithABlankExpectedValue`). `trulic compile fix` and the editor's quick fix insert it into the function's first verify block, or a new block named for the function, by one plan (`CompileFixCommandTests.Default_AddsTheSuggestedRow_WhoseBlankKeepsTheBuildRed`, `SuggestedRowQuickFixTests.QuickFix_AddsTheRowTheMessageNames_AsCompileFixDoes`); a verify block on one line, `verify "s" { (3) == 1 }`, is planned on the formatted text, which both then write (`SuggestedRowQuickFixTests.QuickFix_AddsTheRow_ToAVerifyBlockOnOneLine`). The editor's fix is offered only while the function, what it calls and its rows are as they were when the row was named: the diagnostic carries that hash, so a fix requested on a diagnostic published for older text inserts nothing (`SuggestedRowQuickFixTests.QuickFix_IsNotOffered_WhenTheFunctionChangedSinceTheRowWasNamed`). The expected value is never read from the code: `___` is `TRULIC2002` until the author states it, so the build stays red (`RowSuggestionTests.Rewrite_AddsTheRow_AndTheBlankKeepsTheBuildRed`). `___` is a name nowhere else: a parameter, binding, field or variant named `___` is `TRULIC1008`, as every other `__` name is (`RowBlankDeclarationTests.TheRowBlank_IsRefusedAsAValueName`, `RowBlankDeclarationTests.TheRowBlank_IsRefusedAsAFieldOrVariantName_ByTheParser`). A union input is written as the payload-free variant Z3's model picks (`(Light.Green) == ___`), and a `String` input the question reads only by equality with other String inputs, or not at all, as letters that keep the model's equalities (`RowSuggestionTests.AUnionInput_IsWrittenAsTheVariantThatReachesTheOutcome`, `RowSuggestionTests.AParameterTheDecisionDoesNotRead_IsWrittenAsAnyValueOfItsType`, `RowSuggestionTests.StringInputsComparedWithEachOther_AreWrittenAsLettersThatKeepTheirEquality`). No row is suggested, and the message says so, when an input has no such literal (a String whose length the decision reads, a variant with a payload), the function takes a capability, the encoder stops in the body before the outcome, every input that reaches it overflows a `+`, `-` or `*` on the way (`RowSuggestionTests.InputsThatOverflowBeforeTheOutcome_AreNotSuggested`), or Z3 does not decide (`RowSuggestionTests.AStringInputTheDecisionReadsOtherwiseThanByEquality_GetsNoRow`, `RowSuggestionTests.WhenZ3FindsNoInputARowCanWrite_NoRowIsSuggested_AndTheMessageSaysSo`, `RowSuggestionTests.ABodyTheEncoderDoesNotModel_GetsNoRow_AndTheMessageSaysSo`). Over the root system, 188 of the 513 outcomes get a row; the encoder stopping at a `String` literal (ADR-0028) or a `table` blocks most of the rest (docs/coverage.md). A project that lowers `TRULIC3005` gets no row inserted (`RowSuggestionTests.Rewrite_LeavesTheSource_WhenTrulicJsonLowersTheCode`). `trulic compile fix` runs the rows to find the untaken outcomes; `compile fix --check` does not, since a row it would add is an untaken outcome `trulic compile` fails on and names, so CI runs the rows once (`CompileFixCommandTests.Default_AddsTheSuggestedRow_WhoseBlankKeepsTheBuildRed`).
- **A row counts wherever it runs (#1278).** Every function with a body records its outcomes, and a verify row credits each outcome its path takes in every function it runs, so a caller's rows take a helper's outcomes (`CallerRowsTests.ACallersRow_TakesTheCalleesOtherSide_AndTheObligationIsMet`). Only what the row's subject ran credits: the row's run marks where its subject (the function's call, or the transition with its guards and updates) begins and ends, so a call on a row's input or expected side credits nothing, whatever it calls (`OutcomeObligationTests.ACallInARowsExpectedSide_CreditsTheCalleeNothing`, `OutcomeObligationTests.TheCallsOnARowsInputAndExpectedSides_CreditNothing`), while the subject's own call of that function does (`OutcomeObligationTests.TheSubjectsCallOfAHelper_CreditsIt_ThoughTheExpectedSideCallsItToo`). The mix counts them as a labelled sub-count of by example, `2 outcomes · 2 by example (1 through callers: Price "Price")` (`CallerRows.Summary`, `CallerRowsTests.TheMix_NamesTheCallerCredit_AsASubCountOfByExample`), and a function's doc page quotes them under "Verified through callers", `Clamp(3) → 3 (via Price "Price": (3) == 30)` (`CallerRowsTests.TheQuotes_AreTheCallsOfTheCreditingRows`, `DocsCallerCreditTests`). A quote redacts as each page redacts its own rows: an argument bound to the callee's `@Secret` (or other `blocks`) parameter, a value its tagged return gave, and an input of the caller's row bound to the caller's such parameter read `[redacted]` (`CallerRowsTests.TheQuotes_RedactASecretArgument_AndASecretInputOfTheCallersRow`, `DocsCallerCreditTests.TheHelpersPage_RedactsTheSecretsOfTheCallersRow`), as does an argument that holds a secret at its call site, through untagged functions between (`CallerRowsTests.TheQuotes_RedactAnArgumentThatHoldsASecret_ByItsCallSite`), however a tagged-return call is written and in a `check` clause too (`CallerRowsTests.TheQuotes_RedactATaggedReturn_HoweverTheCallIsWritten`), and a value a pattern binds at a tagged field or a record that shows one (`CallerRowsTests.TheQuotes_RedactARecordPassedWhole_ThatHoldsATaggedField`); a row's literal reads its tagged fields as `[redacted]` on every page (`DocSurfacingAndRedactionTests.ARowsLiteral_ReadsItsTaggedFieldsAsThePlaceholder`). An outcome some input reaches and no caller takes stays owed (`CallerRowsTests.AnOutcomeNoCallerTakes_StaysOwed`). The editor judges a function once every caller's rows ran against the workspace text; a closed caller's answer is kept while its text is unchanged, and an edit of a caller's row re-judges the callee's file, but a caller whose file was not opened this session leaves the function without a `TRULIC3005` until it is, with `trulic compile` the judge (`CallerRowGatingTests`); an `extern` call ends the path (`CallerRowsTests.AnExternCall_EndsThePath_AndTheCallersOutcomesAreStillTaken`). The editor judges a function once every caller in its closure has a current report.
- **A proof counts in source coverage, and says so (#1276).** Each decision outcome is credited with the strongest evidence that establishes it: by example (an executed row took it), by proof only (Z3 finds an input in a proven `forall` claim's domain whose path takes it; the domain holds every assumption the proof makes of its inputs and the `check` clauses of a shape or entity input, or of the record an alias input names, which every value of one passed when it was built, each type read as the declaration it binds where it is written), sampled only (a sampled claim's run took it) or dead. A failed claim credits nothing, and an outcome Z3 cannot decide gets no proof credit. The answers are stored with the claim's proof-cache entry. In the Cobertura report a line's `hits` counts rows, proofs and samples, a line no row reaches carries `proven="true"` or `sampled="true"`, and an outcome a proof or a sample establishes is covered; `examples/PropertyVerification.trulic`'s `Abs` reads 2 outcomes, 1 by example and 1 by proof only. The coverage engine reports the evidence per outcome and per line, and the mix per function and per module. `docs/coverage.md` states the rules.
- **A dead outcome is `TRULIC3022` (#1276).** An `if` side, a match arm or a side of a match guard that Z3 proves no legal input reaches is reported as dead code (`Sign: else branch (line 14) is unreachable: the conditions on lines 9 and 12 leave no input for it. Remove it.`), an error by default that `diagnostics` in `trulic.json` can lower (a lowered error no longer stops the mutation step, which now reads the configured severities). Coverage leaves it out of `branches-valid`, and a line only dead paths reach out of the report. `trulic compile fix` removes it where the system analyzes with no error, before and after the removal: a dead `else` goes (an `if` that ends its block becomes its live side, so the last `else { if … }` reads as `else`), as do a dead `then` of an `if` without `else` and a dead match arm. It removes every dead outcome of the system it can, nested ones included, on one ask of Z3, then asks once more to confirm none is left. A removal that drops the condition is made only when the condition cannot throw or reject (no call and no arithmetic), so a fix never drops a rejection or an overflow. A project that lowers the code keeps its dead outcomes: nothing removes them, so `compile fix --check` passes where `compile` does. The editor reports the same diagnostic: each function with a body has a dead-outcome entry on the live verification lane, which draws no obligation, and the quick fix on the diagnostic makes the same removal. The editor fades the dead code itself (the diagnostic is tagged `Unnecessary` over the branch body, the match arm, the guard condition, or the code after an `if` to the end of its block), with the squiggle at the severity `trulic.json` gives the code; a code set to `"none"` shows nothing. Nothing fires for an outcome Z3 cannot decide. The message names what Z3 used, including a called function's `check` (``the condition on line 25 and the check of `Id` on line 9``) and a rejection in a called function before the outcome. §6.6.3.
- **A shape's or an entity's inline rejection is a real, scoped error member (#751).** `check Balance >= 0 rejects Negative("a balance is never negative")` on `shape Account` declares `Account.Negative`, which a `rejects` clause, a `reject` statement, a row and an arm name as they name an alias's; the bare `Negative` is legal where one visible type declares it. The generated record holds `Account.Rejection`, `Account.Variants` and a static member for each name, with the check's message; a generic record holds them on its non-generic companion (`Box.Empty`). The name may not be a field, an example, the record itself, a member of the generated record, an error type or a member of a visible `error` (`TRULIC2003`), and a record with an inline rejection may not have a field named `Rejection` or `Variants`. Before, such a name was dropped. `TRULIC2171` and `TRULIC2172` now say "a type with checks". The language server treats the name as it treats an alias's: go-to-definition goes to the check, hover shows the scoped name, the condition and the message, references and rename cover the bare and the qualified spelling, and `Account.` completes the record's rejections beside its examples. `docs.json` (schema 0.29) gives a shape's and an entity's check its scoped `rejection` and its `message`. §3.3.
- **A capability call in a declaration's `check` is `TRULIC2119` (#979).** A `check` of a `shape`, an `entity` or a refined `type` alias runs wherever a value of the type is built, so it holds no capability. A call there to a `contextual` function that needs one reached the host, which refused it (CS7036). §4.4.
- **The mutation step derives five more edits (#755).** `ArgumentTransposition` swaps two adjacent arguments whose parameters share a declared type (`Classify(prev, curr)` to `Classify(curr, prev)`). `ParameterTransposition` makes a body read two adjacent same-typed parameters in each other's place, so a row set that is symmetric in two inputs survives it. `RoundingDigitStep` steps `to 2` to `to 1` and `to 3` (never below `to 0`) and `by 0.05` to `by 0.005` and `by 0.5`; a step that changes the result's type is judged by analysis. `VariantValueStep` steps a variant written as a value (`{ Decision: BudgetDecision.Normal }`, `return Status.Open`, `status == Status.Open`) to the next declared variant with the same payload shape, and the table-cell and match-arm steps now step a payload variant to a sibling of the same shape too. `GuardDeletion` removes an `if` without `else` and drops a match arm's `when` guard. Numeric literals and an `Integer` `*` stay out of the catalog (ADR-0019). `mutation-baseline.json` moves to schema 0.3 and names the catalog that measured it, `"Catalog": 2`; a build over a baseline another catalog measured, and every schema-0.2 file, mutates every declaration and says so until `trulic compile --update-baseline` records the new catalog; an acceptance whose two hashes still match holds and keeps its reason. A transposition the declaration reads symmetrically (`a + b`) is not derived. §6.12.
- **A field pattern over a built-in scalar reads its members (#1249).** `String { Length: 0 }`, `Date { Year: y }`, `Bytes { Length: n }` and `Integer { Text: "5" }` read each member as `s.Member` does in an expression: the same type, the same meaning (a `String`'s `Length` counts code points, not UTF-16 units), and the same lowering, so the host never answers with a member of its own. A pattern whose every field binds or is `_` matches every value and closes the `match`; one that constrains a field is partial. A member the scalar does not carry, or a host member the language does not declare (`Uuid { Variant: 1 }`), is `TRULIC2123` at the field, naming the members the pattern can read, and a member that takes an argument is `TRULIC2120`. The proof tier reads a field as the member access; the sampler declines a field pattern over a scalar, as it declines the member access. Time-member field patterns, which analysis passed, broke the host compile before (`Date { DayOfWeek: Saturday }`, `Date { Year: y }`), and probe 688's `Integer { }` arm is now clean. §4.7.6.
- **A landing is a call that can reject (#751, ADR-0041).** A value that becomes an alias value runs the alias's checks: an annotated `let`, a `return`, an argument, a record field and `WireId(i)` are landings. In a function whose `rejects` clause carries the rejection a failed check names, the landing rejects the function with it, as a `reject` statement does; elsewhere, and always inside a lambda, it throws `AliasValidationException` as before. The contract obligations count a landing's rejection: it owes a `rejects` row (`TRULIC3002`), a raised rejection the clause does not carry is `TRULIC3004`, and a declared one the body never raises and no callee hands on is `TRULIC3003`. A landing in one of the function's own `check` preconditions rejects on the clause too, and owes its row. A bare `reject` or `rejects` row whose name two carried owners declare is `TRULIC2170`, naming both. The Z3 tier encodes a `reject` statement and a landing that rejects as paths that produce no value, so an input the function rejects leaves a `forall` value claim's domain, as an input an inlined callee's `check` rejects does: `if (i < 0) { reject E.Neg; }` and `check i >= 0 rejects E.Neg` get one verdict. An inlined callee's landing rejects on the callee's own clause, and a landing the tier does not encode, in the function or in any callee it inlines, refuses the claim. A `forall` `rejects` row that states a payload is refused, because the tier compares the kind only. §3.3, §3.3.1, §3.11, §6.9.2. An alias named `Checked` is `TRULIC2169`, since the type a checked alias emits as routes every construction through a private `Checked`.
- **An alias's inline rejection is a real, scoped error member (#751).** `check value >= 0 rejects OutOfRange("a wire id is not negative")` on `WireId` declares `WireId.OutOfRange`, which a `rejects` clause, a verify row and a match arm name; the bare `OutOfRange` is legal where one visible alias declares it, and two are `TRULIC2170`. The text is the check's message, not a payload: `WireId.OutOfRange("…")` in a row or an arm is the new error `TRULIC2172`. An inline name that is also an error type, a member of a visible `error`, or a member of the alias's generated type (`Value`, `Create`, `Rejection` and the others) is `TRULIC2003`. A body may write `reject OutOfRange;`. A check that names a declared error member rejects on that error's channel. The language server treats the inline name as a member: go-to-definition goes to the check, hover shows the scoped name, the condition and the message, references and rename cover the bare and the qualified spelling, and `WireId.` completes the alias's rejections. Mutation swaps a `reject` of one inline rejection to each other rejection of the same alias. §3.3, §6.1.4.
- **A `rejects` clause names several channels with `|` (#751).** `rejects MathError.DivideByZero | WireId.OutOfRange` joins whole errors, single members and alias rejections in one closed set. The alias name alone is `TRULIC2171`, because the clause names each rejection. A caller propagates a callee's rejections when the callee's set is inside its own. A function whose channels name more than one owner returns one generated union, `<Function>Rejection`, with a variant for each owner and `From` conversions. Rejection completeness (`vc.reject.*`) runs for every channel that names a whole error. A function page's Rejects line names every channel; `docs.json` (schema 0.28) joins them in `rejects`, lists them in `rejectsChannels`, and gives an alias's check its scoped `rejection` and its `message`. The VS Code grammar colours `|`. §4.2, §6.6.3.
- **`match WireId(i) { WireId.OutOfRange => … w => … }` handles an alias's rejection in place (#751).** The explicit alias call as a `match` subject is the handling form. It does not land, needs no `rejects` clause, and is legal in a lambda. The alias's checks may name rejections of several owners, its inline names and members of declared errors; each arm is read against the owner its qualifier names. Where two owners declare a member of one name (`Low.Bad`, `High.Bad`), a qualified arm names one, and a bare arm is `TRULIC2170`. An arm that names a member the call never rejects with is `TRULIC2100`; it reached the host compiler before. §4.2.
- **An unproven landing does not build (#751, ADR-0042).** A landing that the function's clause does not carry, and that no `match Alias(value)` handles, would throw at run time, so `trulic compile` and the language server ask Z3 to prove that the value passes the alias's checks. Z3 reads only the facts in scope: the checks of an alias-typed parameter, field or callee result, the path conditions, an earlier exit from the path and an earlier landing on it. The shared binder gives each landing its scope and path: an `if` side, the code after an `if` one side of which always exits (with or without an `else`), a `match` arm's pattern and its `when`, and a `table` row. A name an arm or a lambda binds is its own value, never an outer one it shadows, and a fact the code states (a callee's check, a nonzero divisor, an earlier landing) counts only where that code ran, so a branch whose condition Z3 does not read gives no fact outside it. An unproven landing is the new error `TRULIC3020` at the value, which `trulic.json` cannot lower. Its message is Z3's counterexample (`` `i` may not be a valid WireId: Z3 found it can be -1, which fails `value >= 0` (WireId.OutOfRange). ``), with each input moved toward zero, or the fact Z3 does not read, and its help line gives the remedies in order: an alias-typed parameter, a guard, `match Alias(value)`, a declared rejection. The editor shows the remedies after the message. A result of a `table` is read where its row matches and no row above it matches, so Z3 can name a counterexample for it. There is no annotation that skips the gate, and the sampler does not answer a landing. Results use the per-function proof cache, and `verification-result.json` (schema 0.8) reports each landing with the claim kind `AliasLanding`; `docs.json` (schema 0.28) gives it the obligation kind `aliasLanding`. The examples and the README had four landings that did not prove: `SplitEvenly` and `SplitBill` now divide by a `Quantity`, and `AmountDue` takes its discount as a `Rate`. §3.3.
- **A guard that restates an alias's check proves it (#751).** Where a path condition reads as a check of the alias with `value` read as the landed value, the check holds at the landing, whatever Z3 reads of it: `if (xs.all(x => x > 0)) { let p: Positives = xs; }` proves `check value.all(x => x > 0)`, which Z3 does not encode. The condition may be one conjunct of an `&&`, the condition of an `if` that leaves taken on its other side, or one of the function's own `check` preconditions; the landing owes Z3 only the checks no guard restates, and one whose every check is restated is verified without Z3. The comparison is exact over the formatted source: a guard that only implies the check is left to Z3, and a name a `match` arm or a lambda rebinds restates nothing about the outer one. §3.3.
- **A constant that fails its alias is `TRULIC2173` (#751).** A constant at a landing that fails a check of its alias fails on every path, so it is an error even when the clause carries the rejection; write `reject`. `dotnet build` judges it without a solver and without a row: a number (a literal, a negated one, `+ - *` over them) with the host's own `long` and `decimal`, and a `String` literal whose `length`, `contains`, `startsWith`, `endsWith` and `==` it reads as the runtime does. Each result of an `if`, a `match` or a `table` is judged alone. A check the build cannot evaluate, and a call over constants such as `Minus(5)`, leave the landing to the gate. An operand of an operator and a verify row's expectation are not landings. A row input that fails the alias of its parameter is `TRULIC2173` at that input. A landing whose rejection the clause carries is `TRULIC2173` too when Z3 shows that the code reaches it and no value it can take there passes the checks; a landing no input reaches is no error. §3.3.
- **A proven landing that throws is `TRULIC3021` (#751).** A proven landing keeps its run-time check. A row or a sample that throws there means that the proof and the run disagree: a soundness defect of the gate, an error `trulic.json` cannot lower. It is raised only where the gate proved every landing of that alias in the function that threw, by the command line and the editor alike; an unproven landing elsewhere hides nothing. `docs/testing/unfalsifiable-surface-taxonomy.md` lists it. §3.3.
- **Two quick fixes on `TRULIC3020` (#751).** The language server offers to declare the rejection with the row from Z3's counterexample (`rejects WireId.OutOfRange` and `(-1) rejects WireId.OutOfRange`), and to wrap the value in `match WireId(i) { WireId.OutOfRange => 0  landed => landed }`, whose fallback is a value the alias's checks accept (the fix is not offered where none is found). A landing in a lambda gets no declare-rejection fix, since a lambda does not raise through the clause. `trulic compile fix` does not change a landing, because each remedy changes what the function means.
- **Mutation judges the landings of each variant (#751).** A variant that leaves a landing unproven does not build, and it counts as distinguished by analysis. A mutated alias check is judged at its landings in every module that imports the alias.
- **Historical numeric rule, superseded by ADR-0044: The proof tier reads host `Decimal` rounding (#751).** An inexact `Decimal` `+`, `-` or `*` was refused before the solver ran. Z3 now reads it as the host's rounding of the exact result, which keeps a value the host holds exactly, does not cross zero or an operand the host holds exactly, and moves the result by at most 1 and by at most `max(|t|·10^-28, 10^-28)` from its exact value `t`. A comparison in a claim gives the same facts as one in a body. A law that holds whatever the rounding is, such as `a + b == b + a` or a bound on a sum of `Money`, proves; a claim whose counterexample depends on a rounded value is refused, and the sampler answers it. `/` and `rounded` over a `Decimal` stay refused in the proof tier. §4.8.8, §6.9.2.
- **The sampler reads an alias value (#751).** It evaluates `.Value`, and a landing whose rejection the clause carries rejects the sample, as a callee's `check` does, so a claim such as `(w) <= w.Value` is sampled rather than refused. A landing in a lambda is read against no clause, since a lambda does not raise through it. §6.9.2.
- **One typing pass types every value of a module (#1241).** The compiler types each value once, before any other rule reads a type, and every later reader takes that answer. The pass is bidirectional: `None`, `[]` and a branch built of them take the type of the slot they fill or of the branch they join, a lambda passed to a collection operation and a variant payload are checked against the callee's slot, and numbers join at the wider type, through `Option` and through a list or map literal a branch builds (a stored list or map converts none of its elements). A value that fills a slot of another type takes one step of the conversion lattice, which `ConversionLatticePolicy.trulic` states as a verified policy. The language reference's §3.15 documents the rules.
- **A value the compiler cannot type is `TRULIC2157`, once for each cause (#1241).** The error names the cause: a name that names nothing, a type name where a value goes, branches that share no type. A value built of an untyped one, or one another rule already refuses, adds no error; another rule's error answers only for the statement it is in and the `let` bindings that read it, so an independent untyped value in the same body is still reported. Programs that analysis passed and the C# compiler then refused now stop here; probes 592, 989, 996 and 1109 move from a host error to this one.
- **A variant of a generic union infers its type arguments (#1241).** `return Box.Full(1);` in a function that returns `Box<Integer>`, `Box.Empty` on either side of a verify row, and `let b = Box.Full(n)` take `Box<Integer>` from the slot or the payload; the type arguments can also be written on the union, `Box<Integer>.Empty`. Analysis passed these before and the C# compiler refused the program (CS0305). A variant that nothing pins is `TRULIC2157` at the variant, naming the parameter and the spelling to write. A call-form payload is checked again against the instance its argument pins, so an argument that gives the parameter two types is refused there, naming both.
- **A `let` takes the type its uses give it (#1241).** `let tags = []; return tags.add(name);` is a `List<String>`, and `let o = None; return o;` takes the return type: a hole in a `let`'s value (the element of `[]`, the payload of `None`, the type argument of a generic variant) takes the one type its uses in the body give it, as a slot, as an item an `add` appends, or as the other operand of `==`. A chain of such lets (`let a = []; let b = a;`) of any length takes the type the last one's uses give. Two uses that give two types are one `TRULIC2157` at the value that names both sites, at the first value of a chain. A `let` over a whole-number constant is an `Integer`, so `let m = 2147483647; let big = m + 1;` is `2147483648` in the program and in the proof. The language reference's §3.15.3 documents it.
- **A bare variant with no slot takes the one visible union that declares it (#1241).** `let s = Pending;` is a `Status` when `Status` is the only visible union that declares `Pending`, and the host spells `Status.Pending`. Two such unions stay `TRULIC2133`, which names both (§3.15.4).
- **A construction of a generic shape or entity infers its type arguments (#1241).** `return Page { Item: p, Next: None };` in a function that returns `Page<Product>`, and `let page = Page { Item: p, Next: None };` with `p: Product`, are `Page<Product>`, from the slot, the fields or a later use; `TRULIC2145` no longer refuses the construction (an `example` still spells its type arguments). A type argument that nothing pins is `TRULIC2157` at the construction, naming the parameter and the spelling to write, `Page<…> { … }` (§3.15).
- **Branches of two shapes join at the one trait both declare (#1241).** `let v = if (p) { bill } else { card };` with `Bill` and `Card` both declaring `Totalled` is a `Totalled`, and `v.Total` reads it; this was `TRULIC2147`. Two traits that both declare, with nothing that picks one, stay `TRULIC2147`, which now names each (§3.15.6).
- **A map literal infers its key and value types (#1241).** `Map { "a": 3, "b": 7 }` is a `Map<String, Integer>`, the same literal at a `Map<String, Decimal>` slot or in a verify row at a map parameter takes the slot's types, and `let empty = Map { };` takes the types of the first `empty.set(sku, qty)`. This was `TRULIC2152` (a construction of a built-in). Keys or values with no common type, and an empty map that nothing pins, are `TRULIC2157` at the literal (§3.15.7).
- **A `forall` binding takes its type from its rows (#1241).** A binding that names no parameter and writes no type is typed by its uses in the block's rows and `where` clause: `forall (k) { (k) == k + k }` on `Twice(n: Integer)` makes `k` an `Integer`, and the claim is proved over it. This was `TRULIC3009`. Uses at two types are one `TRULIC2157` at the binding naming both sites; a binding nothing pins stays `TRULIC3009`, which now names the annotation to write (§3.15.8).
- **A construction can leave out its type where the position states it (#1241).** `{ Amount: 10, Currency: "SEK" }` builds the shape or entity of the slot it fills: a return, an argument, a field, a `let` that names its type, a verify row's input, a `Some` at a slot or a branch at one, so `Total({ Amount: n, Currency: "SEK" })` builds a `Money`. A later use does not decide it: `let m = { … };` and a `{ … }` at a union slot are `TRULIC2157` at the brace, naming the shape or case to write (§3.15.11).
- **A comparison pattern whose operand is no constant is `TRULIC2158` (#880, #1241).** `> k => 1` over a parameter `k` passed analysis and failed in the C# compiler (CS9135); probes 874, 880 and 979 move to this error. Write it as a guard: `_ when n > k => 1`.
- **A union can declare its own `transitions` block (#744).** `union PostStatus { Draft, Review, Published  transitions { … } }` makes the whole union value the state, so a host that owns the status column needs no carrier shape. The block generates `PostStatusTransitions` with one entry per transition and `IsTerminal(state)`. `Name(params): From => To` is the one-line arrow and `Name(params) { … }` holds several; `=> unchanged` accepts a command and keeps the state; `init State`, or `init` as the source of a creation arrow, is the entry, and gives the diagram its start node and reachability its root (`TRULIC2161` when a block does both, `TRULIC2163` for a creation arrow beside a state arrow or on a shape, for a second creation arrow in one transition, and for `init => unchanged`). A union's own transition sets no field, so `with` there is `TRULIC2010`; a member named `NotAllowed` in the union the block rejects with is `TRULIC2003`; and a verify row of a generic union's block runs the instantiation its values pin (`Fill(Empty, 1) is Full(1)` runs `Box<Integer>`, with #1241's inference), while a row nothing pins (`Make() is Empty`) is `TRULIC2145` at the row (the host calls a generic entry such as `BoxTransitions.Make<long>()`). A block declares any number of named `verify` blocks, and a union row takes a bare state (`Submit(Draft) == Review`). A row through a transition whose name is overloaded is typed and run as the overload its arguments select, so `Go(Off, 1, 2)` calls `Go(x, y)` even when `Go(x)` comes first. A row that passes a count the transition does not take is `TRULIC2128` at the row, naming the counts it takes; it used to fail in the generated C#. Overloads over the same arrow draw one diagram edge. The docs print "Starts as" and "Final states", and `docs.json` (schema 0.25) carries `startStates`, `finalStates` and a union's `transitionGraph`. A source payload pattern is reserved (`TRULIC1014`). A state with two or more payload fields is entered by its record literal, `=> Checking { Rid: rid, Nights: n }`, the form `compile fix` writes for the positional one (`TRULIC2067`); the graph used to refuse it as `TRULIC2066`. §3.6.1, ADR-0039.
- **Guarded arrows (#744).** An arrow may carry `when <Boolean>`, and the arrows of one transition are read top down: the first whose source matches and whose guard holds is taken. A chain over a listed state closes on an unguarded arrow or on `otherwise rejects E.Member`, the last member of the transition's block; one that does neither is `TRULIC2097`, so `NotAllowed` stays the refusal of a state the transition does not list. An arrow after an unguarded arrow of the same state, and an `otherwise` every chain closes before, are `TRULIC2049` warnings. A creation transition may hold a guarded chain; one that an unguarded arrow closes before its last arrow is `TRULIC2163`. `trulic compile` proves each guarded chain: an arrow the earlier guards cover is a Failed claim, and on a field machine the proof assumes that the governed field holds the chain's state and that the host's `check` invariants hold, so a guard that contradicts either is one too; a chain closed by `otherwise` reports the inputs that fall through with a witness (printed with `-v`), and a chain outside what the solver encodes is uncertified and named once under `TRULIC3006`. A guarded transition owes a verify row per distinct target (`TRULIC3001`), an `unchanged` arrow one per state it keeps, and a `rejects` row for its `otherwise` (`TRULIC3002`); on a field machine a row ends in the governed field its `is { … }` pattern, record literal or `with` sets. The mutation step gains three arrow operators: `ArrowTargetSwap`, `ArrowGuardEdit` (drop or negate a guard) and `ArrowReorder`. A plain arrow, with no `when`, `with`, target payload or `check`, owes no row outside a guarded chain, so `ArrowTargetSwap` leaves its target alone, and `ArrowReorder` does not swap two plain arrows, which leaves one never taken (`TRULIC2049`). The mutation step's proof tier reruns a transitions block's `forall` claims too. The Mermaid edge label carries the guard, with `|` written `#124;`; `docs.json` (schema 0.26) carries an edge's `when` and a transition's `otherwise`, and `verification-result.json` (schema 0.7) the two claim kinds `transitionArrowReachability` and `transitionFallthrough`. §3.6.1.
- **A claim about a transition (#744).** A `transitions` block may hold `verify "<label>" forall (state, attempts) where … { Fail(state, attempts) == Failed }`. A block states a claim about one transition: its rows call it with the state first and one argument per parameter, a binding that writes no type takes the parameter's type or, for `state`, the host's, and the claim is about the inputs on which the transition succeeds. The proof tier answers it through a function it builds for the transition and never emits, so Z3, the sampler, the cache, the badge, the manifest descriptor and the docs status work as for a function's claim, for union machines and field machines alike. A row that calls a second transition is a parse error, a row calling no transition of the block is `TRULIC2002`, and a wrong argument count is `TRULIC2128`. A transition the tier does not build (capabilities) is `refused` with the reason; an arrow into a payload state builds, and Z3 answers its claim (a false one is `failed`). Where the transition's name is overloaded, a claim is about the overload its rows' arguments select. The proof tier now also builds a case with a payload, as a call (`Hold(n)`) or a record literal (`Checking { Rid: 1, Nights: n }`; a field that holds an `Option`, a `List`, a `Map` or a `Set` refuses to the sampler), compares two values of a union case by case and field by field, reads a payload-free variant as a value, `==` over a union whose variants carry no payload, `==` or `is` with a payload-free variant over a union with a payload state (`Pay(Submitted, amount) == Paid` where `Cancelled(Reason)` is a state; the sampler answers such a claim too), a `with` over declared fields and an `is { … }` row, and names a union input of a counter-example by its variant. A call of a function named like a case of the union it returns (`Held(n)`, where `Held` returns a union with a case `Held`) is the function's call there, as in the generated C#: the proof tier inlines it or refuses it, and the sampler runs it, where both built the case its name spells and a false claim was `verified` (Codex 4408706838). A verify row's call of such a function, a function's row or a transition's, calls it, where the generated manifest left the call bare and did not compile (`TRULIC0001`). `docs.json` (schema 0.26) carries a transition graph's `forallClaims`. §6.9.6.
- **The host API of a transitions block, and its coverage matrix (#744).** Each transition generates `Can<Name>(state, params)`, true exactly when the entry succeeds for the same arguments. A non-generic block whose transitions have names of their own generates `<Type>.Command`, a record union nested in the type it governs (one record per transition, creation ones included, its parameters as properties), and `Apply(state, command)`; a union block also generates `Replay(commands)`, which folds from a declared `init State`, or else from the creation command it must start with, and stops at the first rejection (a shape's or entity's block gets `Replay` with `init { … }`). A variant or field named `Command` beside such a block is `TRULIC2058`. A payload-free union a graph governs is a status column and generates `Name` and `Parse(string)`. A transition named after a generated member is `TRULIC2104`, and a status-column variant named `Name` or `Parse` is `TRULIC2058`. With an entry, a state no route from it reaches is no longer final (nor `IsTerminal`), and a one-state `=> unchanged` arrow enters its state as a self-arrow does. The docs print a "Commands by state" table before the diagram: one row per state, one column per command, and cells such as "→ `Paid` when `amount >= 10`", "keeps `Open`", "otherwise rejects `E.M`" and "not allowed"; a cell whose chain the solver could not state reads "(uncertified)". `docs.json` (schema 0.26) carries the same cells as `transitionCoverage`. §3.6.1.
- **A shape decorates a union's graph rather than declaring it again (#744).** When a union declares its graph in its own `transitions` block, a shape's or an entity's `transitions on Field` block over it names the union's transitions with the shape's own parameters and the `check`, `with` and `fulfills` clauses it adds, indented below the name. The shape gets every non-creation transition of the union, its parameters the union's followed by the shape's, and owes rows for its own clauses only. The shape's entry calls the union's entry, so the union's guards, checks and `otherwise` are read in the union's module only and may call what only that module sees, then runs its own `check` and `with` clauses. Over a generic union's instance (`Box<Integer>`) the union's parameters are taken at that instance, and over an overloaded name each of the shape's transitions calls its own overload. An arrow, `init` or `never` in such a block, a second such block over the union, or a parameter named as one of the union's is `TRULIC2003`; a name that is no transition of the union is `TRULIC2002`. The decorated union keeps `Can`, `IsTerminal`, its diagram, matrix and rows; its entries become internal and the shape generates the producers, `Order.Command` and `Apply`. The shape's graph keeps the union's entry, so its `IsTerminal` and final states are the union's, and its docs page names the union it decorates and draws the union's start node. The shape's clauses reject the union's error union, or any one when the union's transitions reject none. Clauses naming a different one are `TRULIC2056` at the clause, naming both. A shape in another module must import the types the union's parameters and rejection payloads name (`TRULIC2001` at the block). A block with any of these errors is left out, so it raises no follow-on errors. The mutation step edits a shape's clause on every arrow of its transition at once.
- **A transition states why it exists with `because` (#744, §3.6.3).** A transition states it on its header, `Submit because "…" { … }`, which opens a block; an arrow states its own on the line right after the arrow and its `when`, before its `check` clauses (`Remind: [Draft, Submitted] => unchanged` then `because "a reminder never changes the order"`). A `because` after a `check` is still that check's; one after `with` or `fulfills`, and `Submit because "…": …`, are parse errors that say where it goes. Both forms were documented and gave `TRULIC1001`. The page lists them under **Transition rationale** beside each arrow, as it lists a `fulfills`, and `docs.json` carries `because` on an edge, a whole record's command and its arrows and a fact member's arrow, and `transitionBecause` on an edge (schema 0.27). The text moves no Logic Hash.
- **A `transitions` block takes facts (#744).** A group headed by a union's name, `OrderEvent { PaymentCaptured evt: _ => with { TotalPaid: TotalPaid + evt.Amount } }`, takes the variants of that union as facts: each member holds arrows only, its head is a pattern that binds (`Variant name` binds the whole variant; see the D16 entry below), and the source `_` matches every state. What a block declares it may refuse; what happened it must take: every state takes every variant (`TRULIC2029`, which names the variant and the states, says a fact cannot be refused, and comes with a quick fix that adds `Variant: _ => unchanged` to the group), and a fact is refused only through its own `check … rejects E.Member`, which opts the group into `E`; a check that names no error union is `TRULIC2095`. Hovering a group's head says every state takes every variant of its union. A transition named after a union in scope is `TRULIC2003`, since that name heads the union's facts, and so is a fact named like a command, and so is a fact's arrow that enters a state in a block that decorates a union's graph, which the union declares once; a fact that keeps the state stays there. A block names a union's group once: a second group of the same union, on a union's, shape's or entity's block, a block that decorates a union's graph included, is `TRULIC2003` at the second group, naming where the first stands; it used to emit a second `Apply` and `Replay` and reach the host as `TRULIC0001`. A union's own block and the block that decorates it each name the union's group once. A group's head is the union's bare name, so a qualified head (`Lib.Ev { … }`) is a parse error that names the head to write, where it was an `expected {` at the first dot. `never` and `never ever` walk fact arrows. A fact's arrow an earlier unguarded arrow of its variant takes first is a `TRULIC2049` warning, and the graph, the diagram, the fact table and `docs.json` leave that arm out, as `Apply` does. A plain fact arrow (no `when`, `with`, target payload or `check`) owes no row, as a plain command arrow owes none, unless another arrow of its variant is guarded; a fact's other arrows owe a row of facts for each distinct target, one whose last fact is the fact and whose result is the target, and an arrow that only sets fields owes a row that takes its fact (`TRULIC3001`), and a fact that leaves only states a command enters owes a row that starts `from` one of them; rows fold a sequence from the block's seed, `[LockResult.Locked(7)] == AwaitingHotel(7)`, or from the state they name, `[Ev.Refund] from Paid is Refunded` (on a field machine, the seed record with the governed field set to it; `from` on a whole record is `TRULIC2006`, and a state the union does not declare is `TRULIC2002`). That state is a value of the block's union, so a value of another type there, the host's own record among them, is refused as it is at a transition row's state, on a union's block, a field machine and a block that decorates a union's graph alike, instead of failing in the generated C#. So is a row's expected value of another type, `== value` or a field an `is { … }` pattern names, for a row that calls a transition as for a row of facts: its result is the union on a union's block and the record elsewhere, and such a value used to fail in the generated C#, or build and fail the row when it ran. Each group generates `Apply(state, event)`, `Replay(state, events)` and, with a seed, `Replay(events)` on `<Type>Transitions`; a union block with no seed now has `Replay(state, events)` too, which a row from a state folds through. A generic owner's block generates none of them, so a group of facts on a generic shape, entity or union is `TRULIC2006`; it used to reach the host as `TRULIC0001`.
- **A union's type cases take part in a `transitions` block (#744, #1241 D8).** A type case is named by its type on both sides. As a fact, it is a member of its union's group, `PaymentCaptured c: Submitted => Paid when c.Amount > 0`, with `c` bound to the value the union holds; the group owes it (`TRULIC2029`, whose quick fix writes `PaymentCaptured: _ => unchanged`), and a row writes it as the value, `[PaymentCaptured { Amount: 10 }]`, which names the group whose union holds it. As a state, it is named in sources, source lists and `never` (`Resume: Hold => Submitted`), an arrow enters it with a value of its type (`Park(h: Hold): Submitted => h`), and a command with no arrow from it refuses it with `NotAllowed`. The value may be a function's result, bare or through a module qualifier, or an `if` or a `match` whose branches give one (`Park: Idle => Build()`); such a target was read as a state named `Build` (`TRULIC2006`), and the generated C# did not call the function. It carries a payload, so a fact arrow whose target is such a value, or a name its head binds (`Chargeback c: Empty => c`), owes its row, and a rename of the function rewrites the target. Such a value is read whole, as a `with` value is: a call through a receiver (`Idle => n.ToCard()`), or one inside arithmetic, an index or a member read, calls the function, where the host refused it (`TRULIC0001`); a contextual function it calls needs the block's capability, and a fact, which holds none, cannot call one (`TRULIC2119`); a capability it reads is a name only where the block holds it (`TRULIC2002`); and a constant past the `Integer` case it enters is `TRULIC2142`. Each of these reached the host before (Codex 4406570139). A rename reaches a function or a field such a value reads through a receiver. A target whose bare head names a state builds the state, whatever function of that name is in scope, local or imported (`Idle => Held(1)` is `State.Held(1)`): a rejecting function of the name made it `TRULIC2141`, its payload was judged against the function's parameters (`TRULIC2115`, `TRULIC2173`) or, with no such function, not at all (an overflow reached the host), and on a union with a type case of the function's result it entered that case and reached the host as a call the rewrite had left unqualified (`TRULIC0001`); only the payload's own calls are code now, and its constants fill the state's fields (`TRULIC2054`). A call through a module's qualifier, an import's or the module's own name (`Idle => Lib.Held(1)`), is the function's whatever state its last segment names: it enters the type case its result fills, where the head was emitted as a state under the module's namespace (`TRULIC0001`), and on a union with no such case it is `TRULIC2006`. A rejecting call the module's own name qualifies is `TRULIC2141` in a target, a `with` value and a `check` clause alike, where the effect rule did not resolve it and the host refused the value (Codex 4408041126). Every fact owes an arrow from every type-case state, so `Apply` takes every value the union holds; the graph, the diagram, the "Commands by state" table, `docs.json`, `IsTerminal` and `Can` read type-case states, and `init` cannot name one (`TRULIC2006`). A `forall` claim through a type-case state is refused by the proof tier and answered by the sampler. A call of a built-in's constructor beside a union that lists the built-in as a case, `Instant("…")` beside `union Seat(Instant)`, is the built-in's value, and it enters the case only at a slot of that union: before, every such call in the module read as the case, so a function returning an `Instant`, a row expecting one and the payload of `Seat.Instant(…)` refused it (`TRULIC2147`), and at the union's slot the generated C# called a constructor the union does not have. A row's `is { Spot: 3 }` over a field whose union lists `Integer`, `String`, `Boolean`, `Decimal` or `Instant` builds the expected value as the union's case, in a function's row, a command's row and a row of facts alike, where the generated manifest did not compile (`TRULIC0001`). Until then a value a type case held was in no state, so every transition refused it and a group could not name a type case.
- **A fact's head and an arrow's source are patterns, as a `match` arm's are (#744, #1241 D16).** The same parser and binder read them. A head is `Captured` (the case alone), `Captured c` (the whole value), `Captured(amount)` (a payload field by position, arity checked as in `match`, `TRULIC2096`), `Adjusted { Amount: a, Reason: _ }` (by field), a type case by its type (`PaymentCaptured c`, `PaymentCaptured { Amount: a }`) or a closed generic one (`List<Money> xs`). A source is a pattern over the block's state union: `Hold h => Booked(guest) when h.Until >= now`, `Booked(g) => Staying(g)`, `Hold { Until: u } => Free when u < 3`. The names are in scope on the arrow's guard, target, `check` and `with`, shadow a field of the same name, and are typed by the case they match; the emitted `Apply` and command arms match them as C# patterns, and the proof tier reads them as paths into the state and the fact, so a guarded chain over them is proven as any other. Every reading of one payload is one term to the solver, a name a head or a source binds by position or by field, a whole binding's `.Amount`, and a `match` over the binding or the governed field alike, so an arrow whose guard repeats an earlier one through another reading is never taken; a `match` read the payload apart from the others, and such an arrow was reported taken (Codex 4421475692). A `match` over a source's whole binding in a guard (`Parked p => Done when match p { … }`) names the binding's union, as a `match` over the state does, so the proof tier encodes it on a union's own block and a field machine alike; its arms were left bare there and every arrow of the transition was refused (`TRULIC3006`). A source list's patterns bind the same names at the same types (`[Booked(g), Staying { Guest: g }] => Free when g > 0`); one that does not is the new `TRULIC2174`, whose message names each source and what it binds. Patterns bind only: conditions live on arrows as guards, so a literal or a comparison in a head or a source is `TRULIC1014`, and the help writes the `when` guard. `never` names states, with no pattern. The page's fact table prints heads and sources as written, and `docs.json` carries a pattern head as a member's `head` and an arrow's source patterns as `patterns`. The editor renames, completes and finds the names a pattern binds; `Hold h` and `Captured c` are value-name sites. Rename, find references and go to definition also reach a field a transition's guard, target, `with` value, `check` or decorating clause names bare, as the typed table resolves it (a parameter or binder of the same name stays itself), a case's field read through a narrowed binder (`h.Amount`), and each value of a target's payload, read as an evaluated expression (`Held { Amount: amount + 1 }`). A fact head's whole binding keeps the case it narrows to, so `c.Amount` through `Captured c` is the payload's field to the editor too. A head or a source over a union the module imports types its names as it does over the module's own union, so an imported case's payload alias still guards a division by the name (`TRULIC2053`) and a later arrow still reads an earlier arrow's guard over it. A fact head's whole binding of a type case holds the case's value, as a source's does, so `Positive n` over `union Ev(Positive)` is a `Positive` whose check guards `100 / n`. A `rejects` row takes only the facts before the one that rejects, and a whole record's fact arm is credited only by a successful row that checks the record, so a rejected row no longer stands in for the update's row (`TRULIC3001`). A field machine's `init { … }` may seed its governed field with a case that carries a payload (`Status.Held(1)`, `Held { Amount: 1 }`) or a type case's value (`Card { … }`), and starts in that case everywhere the start is read (the graph, the diagram, the docs, docs.json and the rows of facts); before, any value but a name was `TRULIC2006`, and the diagram drew no start for a record seed. A transition named `Initial` in a block that generates `Initial` is `TRULIC2104`, where the generated C# failed with CS0102. A `forall` claim whose transition reads a source pattern's names is refused by the proof tier, with the reason. A source or a head qualified with another union is `TRULIC2098`, bound or not, as a `match` arm is, and a qualifier that names nothing is `TRULIC2157`: `Go: Other.Off => On` in `State`'s block, where both unions declare `Off`, was read as `State.Off`, so another union's state became a transition of this machine (a binding source over it was refused by the host instead). Before, a source pattern was reserved (`TRULIC1014`) and a head bound only the whole value. §3.6.1.
- **A shape's `transitions` block with no field governs the whole record (#744).** Its one state is the record: arrows start from `_` and set fields with `=> with { … }`, it takes commands and facts, and every field is governed (`TRULIC2092`). It has no diagram, no coverage matrix and no `IsTerminal`; its page lists each command's arrows, with parameters, guards and checks, and `docs.json` carries them as the graph's `commands`. Each arrow of a guarded command owes a successful row that checks the record it ends in, and each arm of a fact that sets fields owes a row that takes the fact (`TRULIC3001`). A claim about a whole record's command is built as a field machine's is, a fact's arrows owe invariant preservation for the shape's checks as a command's do, and a requirement an arrow fulfills, and a mutation report, name a kept state as `unchanged` and a whole record's arrow by its updates. A fact's guarded chain gets the arrow-reachability proof a command's chain gets: a shadowed fact arrow is a Failed claim, a guard the solver does not encode is `TRULIC3006` at the fact, and the fact table and `docs.json` mark such an arrow uncertified.
- **`init { Field: value, … }` seeds a shape's or entity's block (#744).** The record sets every field (`TRULIC2153`) and generates `Initial` and `Replay(commands)`; on a field machine its governed field is the start node. `init State` on a field machine names the start node only, so a field machine that takes facts, which fold from a record, is seeded by `init { … }`; `init State` there, or no `init`, is `TRULIC2006`, naming the record to write.
- **A field that holds a union with its own graph, where no block governs it, gets the hint `TRULIC2164` (#744).** A `with` update can set such a field to any state; `transitions on Field { }` makes the field move only along the union's arrows, and `TRULIC2092` then guards it. The hint is an Info diagnostic: the editor shows it, and `trulic compile` does not print it.
- **The editor and the docs show inferred types (#1241).** Hovering any expression shows the type the typing pass gives it, and hovering a `let`'s name shows `let total: Money`. Each `let` that writes no type gets an inlay hint after its name. A verify row or an example on a Markdown page names the type of each value whose text does not (`` — inferred: `[]: List<Money>` ``), and `docs.json` (schema 0.25) gives every row input an `inputTypes` entry and every expected and example value a `valueType` (§3.15.13).
- **The editor greys a type the compiler would infer (#1241).** A `let` annotation the compiler would infer the same without is tagged unnecessary. It stays legal, and no diagnostic code reports it; `let rate: Decimal = 1;` is not greyed, because without it `rate` is an `Integer` (§3.15.13).
- **A union can list existing types as its cases (#1241).** `union Payment(Card, Invoice)` makes a closed type of two shapes, and `union Tender(Card, Invoice) { Cash(Amount: Money) }` mixes type cases with inline ones. Any type can be a case, a built-in or a container such as `List<Money>` included. A value of a case type fills a slot of the union as it is: the case of the value's own type wins, so `"a@b"` at a `union Mail(Email, String)` slot is the `String` case and an `Email` value the `Email` case, and otherwise the one case the value converts to in one step of the lattice (a walk along an alias chain is one step; an alias over `Integer` does not fill a `Decimal` case); `Payment.Card(card)` spells the case. A slot of an alias over such a union takes a value of the union, not of a case. A `match` names a type case as every case: `Card c` binds, `Invoice` matches, `Card { Number: n }` destructures, `List<Money> xs` matches a container case, and a match over every case needs no `_`, while a second arm for one case is `TRULIC2086`. An arm matches by the type of the value the union holds, so a card held by the `Totalled` case of `union Pay(Totalled, Invoice)` matches `Totalled t`. Branches of two case types with no slot join at the one union that lists both. The host form is a `readonly struct` with an implicit conversion per type case and from each inline case's record, so an inline case a pattern narrowed fills its union (`Cash c => Worth(c)`), and the JSON form is tagged, `{ "case": "Card", "value": { … } }`, with the value in the form its own type's parser reads at any depth (an alias as its base, an inline union tagged with `$type`); `Parse`, `ParseDraft` and `JsonSerializer` read it, `JsonSerializer` writes it, and an `Option` reads absent or `null` as `None`. A name a case binds keeps the case's type in the tag analysis: over `Pay`, `Card c => c.Number` carries the `@PII` that `Card` puts on `Number`, and `Cash c => c.Note` the tag of its payload field. A union with type cases may declare a `transitions` block, whose states are its inline cases. A generic union carries no JSON converter and is read through `Parse`. In a generic union a case over a type parameter is filled and matched at the instantiation: with `union Loaded<T>(List<T>, Card)`, `[n, n]` at a `Loaded<Integer>` slot is the `List<T>` case and the arm `List<Integer> xs` matches it (as `Map<String, T>`, `Option<T>` and `List<List<T>>` cases do), an arm for another instantiation is `TRULIC2100`, and the JSON tag is the case as declared, `"List<T>"` (§3.5.3).
- **A union refuses cases it could not tell apart (#1241).** A type listed twice, an inline case named like a type case, two cases one instantiation could make one type (`Map<String, T>` beside `Map<String, Integer>` included, and `Map<T, T>` beside `Map<Integer, Integer>`, while `Map<T, T>` beside `Map<Integer, String>` is legal, as a parameter written twice stands for one type and never for a type that contains it), and two cases one of which is a subtype of the other (a shape or entity beside a trait it declares, as `union Pay(Card, Totalled)` with `shape Card : Totalled`, and two traits one shape or entity of the compilation declares both of) are `TRULIC2166` at the second, or at the shape when it sits in a module the union cannot see; a bare type parameter as a case, `union Loaded<T>(T, Failure)`, is `TRULIC2167`. A value that converts to two cases and is neither, as `5` at `union Tally(Count, Age)`, is `TRULIC2168` at the use, naming both. An inline case named after a member of the struct the union emits as (`Value`, `Case`, `TryGet`, `Equals`, `Parse` and the rest) is `TRULIC2169` at the case, and so is such a union named after one (`union Value(Card)`, and `Variants` or an inherited `object` member such as `GetType`), at the union, as every kind's name is checked against its host type (§2.3); the generated C# failed for each (CS0542, CS0119). Branches that a trait and a union both hold, with nothing that picks one, are `TRULIC2147`, naming each (§3.5.3, §3.15.6).
- **One `trulic.json` makes one system, and every tool acts on all of it (#922).** Every CLI command walks up from the folder it runs in to the first `trulic.json` (the search stops at a folder that holds `.git`, a folder or the file of a worktree or a submodule) and acts on the whole system there: every `.trulic` file under that folder, except files in `bin/`, `obj/`, `.git/` and `node_modules/` and the files the new `exclude` globs match. With no `trulic.json`, a command exits 1 and names `trulic init`. The globs are relative to the root with `/` separators; `**`, `*` and `?` are the only wildcards, matching is case-sensitive on every operating system, and there is no negation. An `exclude` glob that matches no file is `TRULIC4010`. A second `trulic.json` below the root is `TRULIC4013` unless an `exclude` glob matches it, which makes that folder a system of its own: the root then leaves every file in that folder to it. The language server opens the system of its folder by the same rule, and with no `trulic.json` the open folder with the default settings. `.gitignore` is not read.
- **`trulic compile` is the build (#922).** One command parses the system once, analyzes it, runs every claim — claims in parallel (#1014), with the proof cache the language server shares, so a claim the editor discharged is not discharged again — renders the docs into `docs/generated` under the root, writes the reports `--report` asks for, and runs the mutation step. A failed claim still renders, with its badge, before the build exits 1 (#939). `--report junit=<file>`, `trx=<file>`, `cobertura=<file>` and `proofs=<dir>` replace `--logger`, `--logger-file`, `--coverage` and `--proof-artifacts`, and repeat for several kinds. `trulic compile fix` applies the automatic fixes and reprints every source in the canonical format; `--check` writes nothing and exits 1 when a fix or the formatter would change a file.
- **`verify.failOn` in `trulic.json` selects the failing states (#922).** The default is `["failed", "unverified"]`; `"refused"` and `"sampled"` (a `forall` claim Z3 refused and sampling held) join it, and `[]` is the empty set. It replaces `--fail-on` and `--fail-on-only`. The verdict names a state that occurred outside the set: `Build passed (1 failed excluded by verify.failOn — see the rows above).`
- **A declaration whose verify rows fail skips its claims and mutation (#922).** The failed row already fails the build. A skipped claim renders as `_[skipped: rows failed]_`, and `docs.json` (schema 0.22) gives it the status `skipped`. Every other declaration is still verified and mutated.
- **Mutation analysis is a step of the build (#922).** `trulic compile` mutates every declaration whose Logic Hash or rows hash changed against `mutation-baseline.json` at the root, or that the file does not name, and a survivor on a public declaration is the error `TRULIC3017` (overridable in `trulic.json`). The rows hash covers every spec block that can judge the declaration, so a new row re-measures what it judges. `trulic compile --update-baseline` writes the file (schema 0.2; a schema-0.1 file is an error that says to rewrite it) from a passing build, and refuses while a verify row fails or does not run, whatever `verify.failOn` says.
- **A survivor says what kills it, or why it may stand (#922).** When Z3 disproves a survivor's equivalence, the error names the input it found and the boundary row to add — `(20) == 5`, or `(0) rejects PickError.TooSmall` when a check of the function or of a function it calls rejects — and that its expected side is read from the code, so check it against the rule; the input may hold strings, shapes and entities, and the expected side may run an imported function. The language server shows each survivor the build reported as its `TRULIC3017`, and the **Add verify row** quick fix on that diagnostic inserts the row; such a survivor can never be accepted. A survivor whose equivalence check refused may be accepted in the baseline with a written reason: `--update-baseline` records it with an empty `Reason`, which fails the build until it is filled in. An acceptance holds only while the declaration's two hashes match, and an acceptance no survivor needs is a stale-acceptance error. Every build asks the equivalence check again about the accepted survivors of unchanged declarations, so a cold CI build notices when the prover now proves one (stale) or disproves one (an error naming the row). The summary line counts accepted survivors. The equivalence check now assumes the function's `check` preconditions, as the proof tier does, so a function with checks can be decided; one whose checks are what bound its arithmetic is still refused, because the variant's arithmetic is checked with no check assumed. The checks of the functions either side calls are compared, not assumed, so a variant that makes a callee reject on more inputs, through another check, or with another payload is disproved.
- **Hover counts a declaration's mutants (#922).** The status line adds `mutation 7/9 killed (1 equivalent, 1 survived)` from `.trulic/mutation-results.json`, which each build writes, or `mutation pending` once the declaration or its rows changed since the build measured them.
- **Doc-comment crefs reach imported and generic declarations (#922).** A backticked name a module imports — bare or through any qualifier the import gives it — becomes a `<see cref>` through the imported module's generated namespace, and a generic type binds as `Box{T}`. An example member's summary (`Example: Standard - …`) renders its Markdown as every other summary does.
- **`docs.formats` in `trulic.json` selects what the build renders (#922).** The values are `"markdown"`, `"html"` and `"json"`; a missing or empty list means `["markdown"]`, so `docs.json` is written only on request. An unknown value is a config error. A list with neither `"markdown"` nor `"html"` warns `TRULIC4012`, which the `diagnostics` map can raise or silence. `"html"` writes `index.html`, one self-contained page.
- **The build owns `docs/generated` (#922).** Each build renders into a temporary folder and puts it in place of `docs/generated` whole, so a stale page or a file added by hand does not survive a build. Two builds of one system write their docs one after the other: the second waits while the first holds `.trulic/docs.lock` under the root. The `.trulic-docs-manifest` file is gone.
- **The docs index is a tree of the module names (#922).** `README.md` gives each name prefix that two or more modules share a heading, collapses a chain with one module under it into one entry, and lists each module as a link, its outcome badge and the first sentence of its rationale. Its banner says each build replaces the folder.
- **Hover shows a status line, the module rationale and entities (#922).** Hovering a function or a type alias with claims adds one line counting its verify rows and its claims (`verify … forall`) by outcome, from the live results, with a `forall` badge such as `forall 1 sampled(200)`; hovering the module name shows the module's rationale; an entity now has a hover; an extern's hover ends with its `because` text.
- **The docs build to one HTML page (#922, #165).** With `"html"` in `docs.formats`, the build writes `docs/generated/index.html`: every Markdown page, a sidebar and a filter on one page that works offline. The filter matches names and requirement ids; `@Tag`, `trust:` and `missing:` narrow it, and a `?` beside the box explains them. A "has trust entries" box shows only declarations with trust entries. The page ends with the whole-system trust report, the accepted mutation debt, the extern justifications and the obligation map. The output is one element per line, and the one script block (the filter and Mermaid 11.17.2, embedded in the CLI and pinned by hash in `src/Trulic.Cli/Docs/Mermaid/VERSION`) is the same bytes for every system. `eng/update-mermaid.sh` replaces the pinned Mermaid; its MIT notice is in `THIRD-PARTY-NOTICES.md`.
- **The docs carry a trust report (#1047).** Every module page ends with a `## Trust` section listing what its claims rest on, or `No trust entries.`: the externs its functions reach with their `because` text, the `forall` claims refused or only sampled, the verify blocks whose rows observe a canonical capability default, and the mutation survivors the build's mutation step accepts with their reasons (#776). The docs render after the mutation step, so the acceptances `--update-baseline` writes show in the same build, and an acceptance the build voids does not show. `docs.json` (schema 0.24) holds the list as each module's `trust`.
- **The docs carry an obligation map (#204).** Each function with a body gets one line, `Happy paths 1/1 · Rejections 2/3 (missing: TooLarge)`, on its page and under `obligations` in `docs.json`. The language server shows the same line as a CodeLens above the function; a click goes to the covering row, or to where the next row goes.
- **An extern states what the domain trusts in it (#1046).** `public extern F(…): T` takes a `because "…"` clause after its signature. The text appears on the extern's doc entry (`because` in `docs.json`), in the trust report of every module that reaches it, in the hover, and in the `TRULIC3013` message of a `forall` claim it blocks. A `public extern` without one, or with a blank one, warns `TRULIC3019`, which `trulic.json` can raise or silence. Every stdlib extern now has one. The text moves no Logic Hash.
- **A system with no source is the config error `TRULIC4014` (#922).** A root whose `.trulic` files are all missing or excluded fails every command, and a JUnit or TRX report records the abort; it replaces `--allow-empty`.
- **The source generator finds `trulic.json` and the `.trulic` files itself (#1186).** The `Trulic.SourceGenerator` package now carries `build/Trulic.SourceGenerator.props`. It walks up from the project to the root `trulic.json` (stopping at `.git`, a folder or a file) and adds that file, every `**/*.trulic` file in the project folder and every `trulic.json` below it as `AdditionalFiles`; the generator leaves out the files the root excludes, by the CLI's rule. `<EnableDefaultTrulicItems>false</EnableDefaultTrulicItems>` turns the globs off, so a project lists its files by hand; the exclude globs apply to a hand-listed file too. A project with `.trulic` files and no `trulic.json` at or above its folder builds with the default settings and warns `TRULIC4011`, which suggests `trulic init` and is silenced with `<NoWarn>`. `trulic init` no longer writes `AdditionalFiles` into the `.csproj` it creates.
- **A module's `rationale` reaches the emitted C# (#923).** The functions class of the module carries the rationale in its `<remarks>`, one `<para>` for each paragraph, so a host developer reads it in IntelliSense. The rationale appears once for each module, not on each function. A module without functions keeps its rationale in the documentation artifacts only (§2.2.2).
- **Mutation analysis loads most variants once and caches its outcomes (#1201).** A variant whose emitted C# differs from the baseline only in static method bodies joins one shared compilation, and a thread-static switch selects its bodies; other variants, and every variant of a project with extern host C#, compile on their own as before. The executed rows of each variant are stored in `.trulic/mutation-cache/` under the system root, so a second run over unchanged source executes nothing again, and an edited verify row misses. A project with extern host C# is not cached. The reports do not change. On the dogfood gate the run takes 50.9 s instead of 127.9 s, and 35.6 s warm (ADR-0037).
- **A `verify` header takes a `fulfills` clause (#978, #977).** `verify "Heavy Surcharge" fulfills("SPEC-104-B", "GH-123") {` parses on a function, in a transitions block and in a projection, as §6.8 documents and as `proof` already did; the parser answered `TRULIC1001` before. The formatter writes the list back, the doc artifact carries it on every verification, and the Requirements Coverage view anchors a transitions-block or projection verify by its owner. A type-alias verify takes it too (see below).
- **First-class aggregates `sum`, `count`, `min` and `max` (#750).** The four
  most common rule operations no longer need a seed and a curried `fold`:
  `entries.sum(e => e.Spent)`, `entries.count(e => e.Spent > 1.0)`,
  `entries.min(e => e.Spent)`. `sum` totals into `Integer` for a whole-number
  selector and `Decimal` for a decimal one, and refuses a selector that returns
  no number (`TRULIC2120`). `min` and `max` return `Option<T>` — `None` when
  empty, the first of equal keys — and order the key as `sort` does, with
  `TRULIC2125` at an unorderable one. §3.12 documents the set; `average` stays
  out — divide a `sum` by a `count`, guarding the divisor (§4.8.3).
- **Each verify row records the calls it ran (#1281).** A call of a function that declares verify blocks records its arguments (and a contextual function's capabilities), how many `check` clauses it evaluated, the last body statement it began and how it left: the value, the rejection or the exception. Source coverage reads the record, and `verification-result.json` (schema 0.9) carries it on each row as `Calls`, rendered: a kept result holds no value of its run, so it does not keep the run's assembly loaded; a value whose rendering throws is recorded by the type of what it threw, and its row keeps its outcome. A mutation variant's rows, which nothing reads the records of, record none. Recording adds no stack frame: an exception in a function still shows one frame for it, under its own name, at its `.trulic` line. With no verification in flight in the process, an instrumented call reads one static flag before it records anything, and the branch and binding recorders do too. An `Unverified` row, one whose run threw, now counts in source coverage on the lines and outcomes it reached, with the new evidence kind *unverified only*: the Cobertura `hits` and `condition-coverage` count it, a line only such rows reach carries `unverified="true"` (as `proven="true"` and `sampled="true"` mark theirs), and it meets no coverage obligation. `CountsInReport` and `MeetsObligation` in `CoveragePolicy.trulic` decide which kinds do which, and the coverage API names the side of each count: a line's `ReportedOutcomes` and `ObligedOutcomes`, and a function's `UnmetObligations()`. **Breaking:** `LineCoverage.CoveredOutcomes` is now `ExampleOutcomes`, the outcomes rows took, which neither the report nor an obligation counts alone. See docs/coverage.md.

### Changed

- **BREAKING: Host JSON uses the boundary wire forms (#1513).** Shapes and entities read and write scalar fields, options, and lists by their boundary rules. Direct `Integer` fields use the `long` type's quoting preference, then the host options. Lists nested over `Integer` use the innermost `TrulicList<long>` type's preference, then the host options. Generated scalar field converters take precedence over converters in the host options. A required `String` field rejects `null`. A constrained scalar alias takes its base JSON value. An object such as `{"Value":3}` raises `JsonException` at the alias root or as a field value. Non-generic inline unions use `$type` beside their payload. To keep a custom union wire form, remove the `PolymorphismOptions` resolver assignment for that union. Register a converter for the union in the host options. Concrete generic union cases read option, list, and map fields that use a type parameter. For a distinct `Integer` or `List<Integer>` field or declaring-record format, clear explicit `NumberHandling` on each affected property and set its `CustomConverter`. Delegate reads to the generated converter. See [§3.9.6](docs/language-reference.md#396-working-with-generic-types) for the Option alias and legacy date forms.

- **BREAKING: Generated JSON support requires System.Text.Json 9.0.4 (#1513).** `Trulic.Runtime` now owns the shared number and time converters. Generated modules share up to two derived options per host options instance.

- **BREAKING: Body `reject` requires a `rejects` clause (#1520).** A well-formed head without a clause reports `TRULIC3004`. A clause-free signature check can throw a declared rejection. A `rejects` row can assert its kind and payload. The CLI and editor offer a guard rewrite when the resulting check is legal and preserves the guard's effects. See [§4.2](docs/language-reference.md#42-signature--return-types).

- **BREAKING: Builds check mutations without a baseline (#1445).** The first build can now report survivors. A build fails if it cannot run mutation analysis. Use `trulic compile --update-baseline` to let later builds reuse current measurements.
- **BREAKING: A bare `Owner.Case` names the `Owner` visible here, not the slot's union (#1374).** With `import Gq.Lib as L { Get }`, `Get(Status.Full(s))` built the library's `Status.Full` beside a visible `Status` that has no case `Full`, because the slot's union shares the name: a local or imported shape, entity, trait or alias over no union (`type Status: Integer`), or a union or enum that declares other cases (`union Status { A B }`), or an alias over one. `Status` names that declaration, so the call is now `TRULIC2099`, and the message names it and the union the slot takes. Write the case through an import of the library (`L.Status.Full(s)`), or rename the local declaration, or leave the imported one out of its import. A visible `union Status` that declares `Full` was already `TRULIC2099` (`QualifiedCaseNamesakeGridTests`, position `bareCase`).
- **BREAKING: A case value is spelled through a visible owner (#1374).** Under `import Gq.Lib as L { LStatus, Get }` over `type LStatus: Status`, `Get(Status.Full(s))` built, though `Status` is not visible there (`let st: Status` is `TRULIC2001`). It is now `TRULIC2002`, and the message names the alias: write `LStatus.Full(s)`, or import `Status` from `Gq.Lib`. The rule holds in every value position, verify rows and `example` values included, for the call, the record literal `Status.Full { N: s }` and both spelled with a `Variants` holder (`Status.Variants.Full(s)`, `Status.Variants.Empty`). Nothing else admits such an owner: not the import of an unrelated alias whose union shares the name (`import Gq.Lib as L { LStatus }` beside a call to `Gq.Other`'s function, which built `Gq.Other.Status.Full`), and no field named `Status` does, including one of the record a row checks (`("a") is { Status: Status.Full("a") }`). Those are `TRULIC2002` too, and the message names no alias. Nor does it for a case the alias's union lacks: `Status.Count` there is `TRULIC2002` with the generic text, since `LStatus.Count` names nothing either. A record literal or an unslotted call through an owner that names nothing (`LStatus.Full { N: s }` where `LStatus` is not imported) is `TRULIC2002` where it was `TRULIC2157`. A pattern or an example path rooted at the alias's union is unchanged.
- **BREAKING: An untyped map literal of a shape beside a stored map of its trait in an `if` is `TRULIC2147`.** `if (p) { Map { "k": Bill.Ex } } else { t }`, with `t: Map<String, Totalled>` and `shape Bill : Totalled`, built before and is now refused, as `[Bill.Ex]` beside a `List<Totalled>` is: no container converts to one of another element. State the type, as in `let v: Map<String, Totalled> = …`, to keep it building (§3.6).
- **A docs page prints each figure once, below its declaration, and names a matrix row by its verify block (#1382, #1383).** A function with verified rows and no decision reads `**Evidence:** no decision · CC 1`, not `0 outcomes · 0 by rows · …`: a coverage or mutation line prints only the buckets that hold a count. The evidence of a check, a transition or a fact group closes its type's section (`- checks: …`, ``- `Pay`: …``), so the "Outcome owner evidence" section, its `check:` names and the trust report's `Totals` line go, as does the HTML trust report's table of module figures. A "Commands by state" cell links `"lifecycle", row 1` to that row instead of printing `row Commerce.Orders.Order.Order_lifecycle_Case1`. A table leaves out a column that every row leaves empty, the index gives the numeric model once, and a module without a rationale block is its index link alone. **Breaking:** `docs.json` (schema 0.38) names each outcome owner's `declaration`, and the `name` of a transition or fact group, and keeps every counter.
- **Every claim on a docs page prints its result, and `docs.json` types a value and an expectation (#1392).** A build that runs no claims writes `_[not run]_` beside each claim, and a claim the run answered nothing writes `_[no result]_`; both printed no badge before. **Breaking:** `docs.json` (schema 0.36) writes a claim's `result`, a value as `shown` or `redacted`, and an expectation as `compares`, `matches` or `rejects`, each with a `kind`; see `docs/spec/doc-artifact.CHANGELOG.md`.
- **Breaking: a defect Z3 reaches fails the claim when the run meets it there (#1261, ADR-0009).** A `forall` claim whose body can overflow, or convert a value its target cannot hold, was refused with `TRULIC3016` and sampled, so a defect that no sample hit left the claim `sampled(N)` or refused. Now the run replays Z3's model of the defect, as it replays every Z3 counterexample since #1049. If the run meets the same defect at Z3's input, the claim is `failed`: `arithmetic overflow is reachable — counter-example: n = 4611686018427387904`. A model that the run does not confirm, and a defect that Z3 cannot decide, keep `TRULIC3016` and the sampler. A sampled failure on that route ends with `(Z3 refused to prove it: …)`. The mutation catalog moves to 6, so a project measures every declaration again until `trulic compile --update-baseline` records the new catalog (`RoundingTieGridTests.AReachableDefect_IsFailedByZ3_AndTheRunConfirmsIt`).
- **Breaking: a variant of a declared `union` or a kind of a declared `error` renders as Trulic constructs it (#825).** `Status.Active.Text` is `Active`, not `Active { }`; `Status.Ready("a").Text` is `Ready("a")`, not `Ready { Label = a }`; and a variant with two or more fields renders by name, `Sized { Count: -2, Label: "b" }`. A `String` field prints as a quoted string literal, as does a field whose alias chain ends at `String` (at a generic union's type argument too, `Box<Label>`: generated aliases over `String` implement the new `Trulic.Runtime.IStringAlias`) and a type case that holds a `String` (`"Unknown"`, apart from the inline case `Unknown`), and a nested variant recurses. A string inside a container stays unquoted, and a shape keeps the host spelling. The rendering is one way: nothing parses it back. One owner renders it, so the text changes on all seven surfaces that route through it: `.Text` (`TrulicText.Of`), a failing verify row's actual and expected (`TrulicRender`), and the `ToString` of `Option`, `Result`, `ParseResult`, `TrulicList` and `TrulicMap`. An `error` kind follows the same rule, so a captured call that rejected reads `Rejected Negative`, not `Rejected Negative { }`; a verify row that expected a value and got a rejection prints `rejects` and the kind in the same spelling (`rejects Blocked("a")`), and a captured trace prints each binding as the row prints its actual, and so does a caller-credit quote on a doc page (`rejects Fault.Bad(0)`). `ExternFault.Unexpected` renders by its fields too, `Unexpected { Extern: "Lookup", ExceptionType: "System.IO.IOException", Detail: "…" }`. A built-in union is unchanged. The generated variant and error records implement the new `Trulic.Runtime.IDeclaredVariant`. Captured verify traces and goldens that hold a union value change text for a program that did not change. §3.1.2.
- **A `forall` claim reads only its bindings (#1310, #1311).** A row or `where` clause that reads an enclosing parameter omitted from the list is `TRULIC2184`. Z3, the sampler and typing use exactly the listed bindings. **Breaking:** run `trulic compile fix` to migrate claims that relied on implicit parameters.

### Removed

- **`projection` (#744).** A read model is a shape's `transitions` block that takes its union's facts in a group headed by the union's name: `init { … }` is the projection's `init`, each handler a fact (`PaymentCaptured evt: _ => with { TotalPaid: TotalPaid + evt.Amount }`), and its rows stay as written. A `projection` declaration is `TRULIC2160`. `trulic compile fix` merges it into the shape of its name in the same module when each handler is `return state;` or `return state with { … };`, and leaves it as written, naming the reason, when the module declares no such shape, the shape already has a `transitions` block, a handler does anything else, its events are not a union or an alias of one, the union's name means something else in the module, a comment outside its verify blocks would be lost, or the merged module would add an error to the system's analysis, which then names the first one (a moving fact no row takes, `TRULIC3001`; a rejecting call in a fact's `with`, `TRULIC2141`; a `rejects` row in a group whose facts carry no `check`, `TRULIC2007`); `compile fix --check` fails while one is left. A projection's `rejects` is dropped, since a merged handler has no `check` to refuse with. A projection over an alias of a union merges as a group of the union, and when the union is declared in another module and not in scope, its name joins the module's import of that module, or a new `import`. The generated `<Name>Projection` class goes with it: `<Name>Transitions.Initial`, `Apply` and `Replay` replace its `Initial`, `Apply` and `Replay`. The VS Code grammar loses the projection body rule and its scope, and no longer treats `projection` as a declaration keyword or a recovery boundary. A module page loses its Projections section, and `docs.json` (schema 0.27) its `projections` array and the `projection` key of a requirement anchor; a block's `transitionGraph` carries the `init` record and its groups of facts (the `handles` key) instead. `TRULIC2140`, an emitting call in a projection handler, is retired with the handler; an effectful call in a fact or in a block's `init` record is `TRULIC2141`, and so is a civil conversion that rejects (`at.at(zone)`) there, in a command's `with` or in a declaration's `check`, which reached the host as `TRULIC0001`. The checks of a group reject into the one union its first check names (`TRULIC3004` names a member of another), and a variant of that union no fact rejects is `TRULIC3003`, as for a projection's contract. §3.6.1.
- **`TypeAliasDecl.RejectsType` (#751).** No source could write a Result-bearing alias; the emitter, typer, doc emitters, JSON schema and language server stop reading it.
- **`compile check`, `compile verify`, `compile docs`, `compile emit`, `compile format`, `compile mutate`, `compile run`, `compile proof status` and `compile proof export-cache` (#922).** `trulic compile` is the one build and `trulic compile fix` the one rewrite. Their flags go with them: `--output`, `--stdout`, `--format`, `--include-mermaid` (a module page already carries its state diagrams inline, so no `.mmd` file is written), `--deterministic` (`docs.json` never carries a timestamp), `--no-verification-status`, `--no-cache`, `--allow-empty`, and every `compile mutate` flag. The `proof-status.json` sidecar and its schema, and the mutation-run JSON artifact and its schema, are removed.
- **`trulic init --no-tool-manifest`, `--no-config` and `--no-ci` (#922).** `init` always writes the tool manifest and `trulic.json`, and writes no CI workflow: `trulic compile` is the gate wherever a project runs it.
- **`--input`, `--config` and `compile mutate --target` (#922).** A command acts on the whole system its `trulic.json` holds, so no option narrows it. Run a command inside the folder of the system you mean; a folder that should be a system of its own needs its own `trulic.json` and an `exclude` glob in the parent. The `docs.root` and `docs.runs` keys of `trulic.json` are removed too: the docs of a system always go to `docs/generated` under its root, and either key now warns as an unknown field (`TRULIC4002`).
- **The "Verified behavior" list and the `<remarks>` sections in the XML comments of generated C# (#922).** The generator runs no claim, so the comment no longer lists verify rows as verified behavior, and a row's `@Secret` literal no longer reaches it. Constraints, examples, identity, transitions and variants left the XML as well. The comment is the `///` summary, with its Markdown rendered — a code span is `<c>`, or `<see cref>` when it names a declaration of the module — and the module rationale on the functions class; everything else is in the rendered docs.
- **The `generatedAt` field of `docs.json` (#922).** The artifact is the same bytes for the same source; `docs.json` is schema 0.23.

### Fixed

- **Qualified match patterns compile and run (#1511).** A nested case in an instantiated generic payload and a module-qualified shape pattern work in plain matches and in handling forms. A foreign rejection kind in a scalar handling form or an Option match gets a diagnostic at its arm.

- **A state-taking transition reserves `self` for its state (#994).** `TRULIC2192` points to a parameter named `self` and asks the author to rename it. See [§3.6.1](docs/language-reference.md#361-declarative-state-transitions-transitions-block).

- **Whole-result verify rows accept values of a union's type cases (#1520).** A function's executable `==` and value-form `is` rows use the same case conversion as its return slot. See [§3.5.3](docs/language-reference.md#353-cases-named-by-a-type).

- **A handling form can cover a union's success cases without a wildcard (#1520).** The success arms follow the plain union match rule. The rejection kinds retain their own coverage check. See [§4.2](docs/language-reference.md#42-signature--return-types).

- **Rejection branches can name an alias's rejection and reuse its message (#1535).** Analysis refuses supplied arguments or braces on such a result in a function check or body. It reports `TRULIC2115` for a non-text scalar in a type's own check message slot and `TRULIC3004` for `[]` or `None` in a function check with a resolved rejection channel. A branching expression in the condition of an `if` can return different aliases of `Boolean`. Analysis reports incompatible results before C# emission. Compile fix and the editor advise conversion when the guard can form a valid check.
- **BREAKING: Computed rejections owe verification rows (#1535).** A branch contributes the members its reachable results raise. Other computed error values contribute the members they can hold. A handling arm can raise its narrowed binding under a clause that carries that member.

- **BREAKING: A constructed option can now require proof at `Some(b)` (#1537).** When `b` converts from a shape to its alias, the completed option can land at a checked alias over `Option`. If the function does not carry the rejection and the compiler cannot prove the outer check, it reports `TRULIC3020` at `Some(b)`; the outer check `value == None` reports `TRULIC2173` there instead. See §3.3.
- **BREAKING: Invalid rejection heads fail before code generation (#1535).** When a function declares `rejects E`, a head such as `s.contains("x")` that reads a Boolean gets `TRULIC3004` in a `check` or body `reject`. The same rule applies to an extern's `Result<T, E>` checks. With `rejects E.A | E.B`, a rejection head with an arm that produces `E.C` also gets `TRULIC3004`. A body that writes `reject Code.Worse("x");` for a rejection declared by an alias or record gets `TRULIC2172`. Write the member alone to use the declaration's message, or declare an error variant with a `String` field for text that varies by use. See [§4.2](docs/language-reference.md#42-signature--return-types).
- **A stored instance of a generic shape, entity or union lands at another instance of its declaration when each type argument widens (#1480).** With `union Two<T> { Both(X: T, Y: T)  Nope }`, `let x = Two.Both { X: U(), Y: U() }; return x;` over `U(): UserId` in a function returning `Two<Integer>` passed analysis and failed in the host (`CS1503`); the value is now rebuilt at `Two<Integer>` by its variant, and its rows compare the rebuilt value. A stored `Pair<UserId>` at a `Pair<Integer>` slot, which was `TRULIC2146`, lands the same way, field by field, as does a `List<Pair<UserId>>` a `let` holds at a `List<Pair<Integer>>`, which failed in the host. A type argument converts as a type argument: it reads down its alias chain to its base, enters a union it is a case of (`Box<UserId>` at `Box<Choice>` over `union Choice(UserId, Integer)`), or widens as a number (`Box<Integer>` at `Box<Decimal>`), bare, inside a `List`, an `Option`, a `Map` and another instance, at a return, an argument, a field, a branch and a row's expected value; a union that lists types as its cases is rebuilt by the case it holds. Nothing narrows: `Two<Integer>` at `Two<String>` or at `Two<UserId>` (a type argument enters no alias), which for a union failed in the host, and `Box<Count>` at `Box<Money>` (one alias at another) are one `TRULIC2146` at the value, which names the argument that does not convert. Two instances of one declaration compare only at the same type arguments, so an `==` or `!=` of two is one `TRULIC2146` with that reason in either order, bare or inside a `List`, an `Option` or a `Map`, stored or built (`es == [s]`, `eo == Some(s)`, `[e] == [s]` and `em == Map { "a": s }` for an `s: Two<UserId>`, an `e: Two<Integer>`, and an `es`, `eo` and `em` that hold `Two<Integer>`), where several of those forms failed in the host (`CS1503`); and two branches with no slot join no two instances, so they are `TRULIC2146` for a union as for a shape, where a union's join was `TRULIC2115`; `Box<UserId>` beside `Box<OrderId>` keeps its rules (#1493). A rebuilt instance at an alias with a check over the slot's instance owes the landing proof (`TRULIC3020`), whole or as an element, as the alias's own instance does. A recursive declaration terminates: `union Tree<T> { Node(V: T, Kids: List<Tree<T>>)  Leaf }` stored at `Tree<UserId>` and returned at `Tree<Integer>` builds and runs, by a conversion that calls itself. A field that passes its declaration's own type parameter to a generic declaration, such as `Kids: List<Tree<T>>` or `P: Pair<T>`, was `TRULIC2052`; its boundary parser now takes the parameter's parser from the declaration's, so the tree parses from boundary input at every depth. At #1480, a type case and an alias base over such a type still reported `TRULIC2052`. #1520 extends delegation to type cases (`StoredInstanceLandingE2ETests`, `StoredInstanceGridTests`, `StoredContainerAliasLandingGridTests`). See [§3.9](docs/language-reference.md#39-generic-types).
- **A stored container of a union's case lands at the same container of the union, and one of a number at the same container of a wider number (#1477, #1491).** With `union Choice(UserId, Integer)`, a stored `List<UserId>` returned at a `List<Choice>` passed analysis and failed in the host (`CS1503`); each element now enters the `UserId` case, and a `match` over it takes the `UserId` arm. The same holds for a `Map`, an `Option` and a `Result`, at any depth, at every slot, on a row's expected side and in a join, for an element that is the case's own type or reaches it down its alias chain, a container case such as `List<Card>` at `union Hand(List<Card>, List<Totalled>)` included. A stored `List<Item>` at a `List<Choice>` over a shape case `Item`, which was `TRULIC2147`, lands too. `List.Repeat(if (f) { ids } else { [id] }, 1)` at a `List<List<Choice>>` failed in the host and builds; a `List.Repeat` that no slot types is now spelled at its list's element, which the host inferred before. `a == b` over a `List<UserId>` and a `List<Choice>` failed in the host (`CS1503`) and compares each `UserId` as the `UserId` case. An `Option<Integer>` at an `Option<Amount>` over `union Amount(Decimal, String)` still builds, now through `Amount`'s constructor where the host's implicit operator ran, and an `Option<Integer>` at an option of a union with a `type Qty: Integer` case, which failed in the host, enters the `Qty` case. A value that enters a case through an alias with a check is a landing of that alias: `let x: Pick = n` over `union Pick(Qty, String)` with `Qty` checked built with no proof and threw at run time; it now owes the proof (`TRULIC3020`), rejects on a clause that carries the check's rejection (whose member was reported unused, `TRULIC3003`), and inside a stored option owes the element proof. `Option<Integer> == Option<Amount>`, which failed in the host, is `TRULIC2147`, as `Integer == Amount` is. Outside a container an equality of a union and one of its cases stays as it was (`TRULIC2147` with the union first), and `person == who` where `Person` fills the trait case of `Who`, which failed in the host, is `TRULIC2147`. A `Map<Integer, Decimal>` beside a `Map<Decimal, Integer>` joins at `Map<Decimal, Decimal>`. A stored `List<Integer>` at a `List<Decimal>`, a map's values and keys, and `List<List<Count>>` at `List<List<Decimal>>`, which were `TRULIC2115`, widen element by element; nothing narrows. One alias does not fill another inside a container either: a stored `List<Count>` at a `List<Money>` (`type Money: Decimal`), which was `TRULIC2115` naming the two bases, and an `Option<Count>` at an `Option<Money>`, which failed in the host, are `TRULIC2147`, as `Count` at `Money` is; so is a row's expected `List<Count>` where the result is an alias over a `List<Money>`, which the row builds at that alias and which failed in the host on the base. A stored container whose element enters no case of the slot's union, or is built in where the slot's element is declared, or the reverse, such as a `List<String>` at a `List<Choice>` or an `Option<Choice>` at an `Option<UserId>`, passed analysis and failed in the host; it is now `TRULIC2147` at the value, naming the two elements. The `TRULIC2115` for a stored element that does not convert now says that a list converts its elements one by one (`CaseContainerLandingE2ETests`, `StoredContainerScalarGridTests`). See [§3.5.3](docs/language-reference.md#353-cases-named-by-a-type).
- **Generic payloads retain their stored-conversion boundary (#1517).** A List or Map payload that needs Result-arm conversion reports `TRULIC2146`. Unchanged Result elements and existing direct conversions retain their behavior. See `GenericPayloadLandingTests.ResultDependentPayloadAdmission_StaysWithinItsBoundary`.

- **A stored container lands at a slot of another element through a `Result`, a `let` its uses type, a `fold` step and a row's expected side; a whole-number literal at a union of an alias and `Integer` builds (#1454, #1464, #1467, #1469, #1479, #1215).** A `List<Result<Integer, String>>` returned at a `List<Result<UserId, String>>` passed analysis and failed in the host (`CS0029`); each success now lands as a `UserId`, and each error keeps its arm and value, also in the error arm, through an alias to the base and inside a `Map`. An arm that enters an alias with a check owes the landing proof (`TRULIC3020`), as a list element does. The same holds for a rejecting call's value returned directly or held by an annotated `let`, which failed in the host for a `List` too, and for a scalar: `return Raw(n);` with an `Integer` success in a function returning `UserId`, `Decimal` or an alias over `Decimal`, a `UserId` success returned at `Integer`, and `let x: UserId = Raw(n);` read as `x.Value`. Such a value held at an alias with a check now rejects as the check does, where it threw at the landing (`TRULIC3021`). `let x = [Other(), Valid()]; return x;` over a `List<Integer>` and a `List<UserId>` at a `List<List<UserId>>` failed in the host; a `let` that its uses type now converts a stored container its value holds as a written type would (§3.15.3), in either order; that type is still no target for a merge of sibling aliases (`TRULIC2093`). `[1].fold(Base(), acc => i => Alias())` with a `List<Integer>` seed and a `List<UserId>` step failed in the host, and so did the other direction, which now runs `UserId`'s checks on each element as a `map` callback does, and so did a step that builds its value, `[2]` at a `List<UserId>` seed or `Some(n)` at an `Option<Decimal>` one; a step of a number the seed's element does not hold, which passed analysis, is now `TRULIC2115` at the step's result. `Some([1])` on a verify row of a function returning an alias over `Option<List<UserId>>` failed in the host. `return 2;` at `union Choice(UserId, Integer)` failed in the host (`CS0121`); it now builds the `Integer` case, also at an annotated `let`, an argument, a list element, a negative literal and on a row's expected side. A comparison of two numbers inside a `Result` joins as one inside a `List` does. Analysis of a recursive alias such as `type Pile: List<Result<Integer, Pile>>` no longer overflows the stack, and a `List<A>` at a `List<B>` over `type A: List<A>` and `type B: List<B>`, which overflowed it, converts element by element at every depth. A `map` callback that gives a stored `Option` of another number at an `Option` element builds. A stored list, map, option or result whose element, payload or arm is a container where the slot's is a scalar, or the reverse, such as a `List<List<Integer>>` returned at a `List<UserId>` or an `Option<List<Integer>>` at an `Option<UserId>`, passed analysis and failed in the host (`CS1503`); it is now `TRULIC2115` at every slot, a `let` its use types included (`StoredContainerScalarGridTests`, `LandingConversionE2ETests`).
- **Comparisons of two container kinds, of `Result` payloads with no equality, and stored containers of another element on a row's expected side are refused in analysis (#1440, #1455, #1465).** `xs == o` over a `List<Integer>` and an `Option<Integer>` passed analysis and stopped in the host (`TRULIC0001`); it is now `TRULIC2116` at the comparison, for every pair of `List`, `Option`, `Map` and `Result`, at the top, nested, through an alias, and beside a constant such as `Some(1)` in a body. `List<Result<Integer, String>> == List<Result<String, String>>` is `TRULIC2116` too, in either arm. On a row's expected side, `() == if (p) { texts } else { ints }` for a `List<Integer>` function is `TRULIC2115` at `texts`, as a `return` of it is, also inside a list or map literal, a `Some`, a `List.Repeat` item or a `map` callback. A stored `List<Result<Integer, String>>` at a `List<Result<String, String>>` slot is `TRULIC2115` at the value, as a list of another element is. See [§3.3.1](docs/language-reference.md#331-coercion-lattice-nominal-isolation).
- **BREAKING: Written Map/List constructions expose their checks (#1517).** A construction with written type arguments now exposes the outer and element alias checks of its stored conversion, including shape fields and annotated bindings. Existing proof and rejection rules apply. See `TypedContainerLandingTests` and `ListBuilderProofTests`.
- **BREAKING: Constructed lists owe the outer alias check (#1517).** A list literal or builder such as `[b].add(c)` now checks the completed list at a compatible alias slot. Exact-element builders also check only the completed list. This includes generic case payloads, shape fields, and annotated bindings. Supply proof where the encoder supports it, or carry the rejection and verify its row. A previously accepted unproved landing can now report `TRULIC3020`, and a carried rejection with no row reports `TRULIC3002`. See `ListBuilderProofTests` and `ListBuilderExecutionTests`.

- **An unannotated `let` over a list of a generic shape reads its members (#1473).** With `shape Box<T> { V: T }`, `let q = [Box { V: n }]; return q.map(x => x.V).Length;` was `TRULIC2123` "Member 'V' is not declared for this value", and `q.add(Box { V: n })` was `TRULIC2132` naming `List` and `Box`. A `let` over a list, a `Some`, an `if` or `match` (also one with an empty result, such as `if (b) { [Box { V: n }] } else { [] }`), an `add` chain, a call-form variant or another `let` that holds a generic construction now holds its instance (`List<Box<Integer>>`), as the program with that type written does: `map`, `filter`, `fold`, `get`, `match` and `add` read it, `[q, [Box { V: 2 }]]` builds, and so does a later `let` over it, such as `let k = q.map(w => w.X)` over `[W { X: Box { V: n } }]`. `Some(q)`, `W { X: q }`, `[q, q]`, `q == [Box { V: 1 }]` and `if (b) { q } else { [] }` passed analysis and then failed in the C# compiler (`TRULIC0001`); they now compile and run. A wrong item, `q.add(Box { V: "s" })`, is the `TRULIC2115` at `"s"`. Where the value is a construction with a type argument that nothing pins (`Opt2.Nil`), the name has no type: the value's `TRULIC2157` is the one error, with no `TRULIC2157` at a callback parameter, an `Option` binder (`Some(x)`) of a `match` over the name, or for a parameter of a construction or a brace variant that only a field reading the name gives evidence for (`W { X: q }`, `Duo.Both { A: q, … }`, also nested, as `W { X: [W { X: q }] }`), while a parameter the name does not reach keeps its own; a binder of a generic variant's pattern (`Opt2.Has(v)`) and a member read through another `let` over the name are not covered yet. A list, `Some` or map that holds such a value (`[Opt2.Nil]`) keeps its type, as before: a slot judges it (`TRULIC2147` for `List<Opt2>` at `List<Integer>`), `q.add(Opt2.Has(n))` is the `TRULIC2132`, `q.Length` is an `Integer`, and only the construction parameter that a field over the name alone gives evidence for (`W { X: q }`) reports nothing more. A member the partial type does not declare, read directly off the name (`q.Lenght`), is still the `TRULIC2123`. A generic construction whose field holds such a value, as `W { X: [Opt2.Nil] }` or `W { X: Some(Opt2.Nil) }` with `shape W<T> { X: T }`, infers no instance from it: for a `let` over the construction, its `TRULIC2157` is the one diagnostic, where that was a `TRULIC0001` from the generated C# (§3.15). An inline member read, `W { X: [Opt2.Nil] }.X`, gives the `TRULIC2123` that the bare `W { X: Opt2.Nil }.X` gives. Where the value holds a construction refused for sibling aliases at any depth outside a map (in a list, a `Some`, a branch or another construction) and no slot reads the name, the name has no type too; a map keeps the type its parts have alone, so a name over a map that holds one (or over a list, branch or map of such maps) keeps it, and `m.Nope` is still the `TRULIC2123`, as it is over a list, a `Some`, a construction or a branch of them, whose holder is known (`let m = [[Quad { A: o, B: u, C: r, D: r }]]; let z = m.Nope;`), while a member the holder declares, such as `m.Length`, or one read off an item of it (`x.A` after `let x = m[0]`), gives nothing more: otherwise the `TRULIC2093` is the one diagnostic, with no `TRULIC2121` naming `List<Quad>` or `W<List<Quad>>`, and a member that a callback or an `Option` binder over the name reads gives nothing more. A name that a slot reads, directly or through a `let` over it (`let c = q; return Gt(c);`), holds the instance its value gives, where there is one, and the slot judges it: `let q = [Quad { A: o, B: o, C: 1, D: 1 }].add(Quad { A: o, B: u, C: "a", D: "b" }); return Gl(q);` now also gives the `TRULIC2146` for the `List<Quad<OrderId, Integer>>` at `q`, which without the refused item was a `TRULIC0001`. Where the value gives none, as `[Quad { A: o, B: u, C: r, D: r }]` does, a name that a slot reads has no type either, and nor has a `let` over it (`GenericLetTypeTests`, `ValueSlotTypingE2ETests`, `InferredTypeHoverTests`). §3.15.3, §3.3.1.
- **Each argument at a type parameter is judged for sibling aliases, also after the first conflict and after a row pins its instance (#1473).** With `O(): OrderId` and `U(): UserId`, the row `Fill(Empty, 1, O(), U())` over `union Box<T>` and `Fill(x: T, y: T, z: T)` passed analysis and ran with `T` an `Integer`, while `Fill(Empty, O(), 1, U())` was `TRULIC2147` at `U()`; over stored lists, `Fill(Empty, Ns(), Os(), Us())` stopped in the host (`TRULIC0001`). Each order is now one `TRULIC2093` at the later sibling, as a construction gives. A row argument after the row pins its instance is typed at its instantiated slot, and a builder or a branch there is no evidence, so `Fill(Empty, 1, [O()], [U()])` at `List<T>` slots still builds. A construction, a variant and a row now report every sibling pair: `Quad { A: o, B: u, C: r, D: f }` over `shape Quad<K, V>` gives one `TRULIC2093` for each parameter, three siblings at one parameter give one at each later sibling, and `Pair { A: ma, B: mb }` over a `Map<OrderId, RoomId>` and a `Map<UserId, FloorId>` gives two at `mb`. The refusal no longer hides another one: `Quad { A: o, B: u, C: 1, D: "s" }` also gives the `TRULIC2115` at `"s"`. Evidence of a type the parameter already has is not compared again, so 2,400 fields of one type no longer make 2,878,800 comparisons (`GenericEvidenceSetTests`). §3.3.1.
- **A later read of an unannotated `let` gives no slot to a construction refused for sibling aliases (#1473).** With `G(q: Quad<OrderId, RoomId>)`, `let q = Quad { A: o, B: u, C: "a", D: "b" }; return G(q);` gave a `TRULIC2115` at `"a"` and at `"b"` that named `RoomId` beside the `TRULIC2093`. It now gives the `TRULIC2093` alone, and `C: 1, D: "s"` gives the `TRULIC2115` at `"s"` against `Integer`, as the program without the read does. For the same reason `C: "x", D: r` moves its `TRULIC2115` from `"x"`, against `RoomId`, to `r`, against `String`. Where a peer's own type gives the slot, the fields are refused there: read as a `P2<Quad<OrderId, RoomId>, Integer>`, `P2 { A: Quad { A: o, B: o, C: r, D: r }, B: Quad { A: o, B: u, C: f, D: f }, C: [] }` now also gives the `TRULIC2147` at each `f`, as with `B: o`, and so does another element of a list, another result of a branch or another entry of an open map literal. That slot is the peer's even where the read gives another: read as a `P2<Quad<OrderId, Integer>, Integer>`, `C: "x", D: "y"` beside that peer is refused against `RoomId`, not `Integer`. Other results whose own types differ give no slot, so `[Quad { A: o, B: o, C: r, D: r }, Quad { A: o, B: o, C: 1, D: 2 }, Quad { A: o, B: u, C: "x", D: f }]` read as a `List<Quad<OrderId, RoomId>>` gives what it gives unread in either order of its first two elements: the `TRULIC2115` moves from `"x"`, against `RoomId`, to `f`, against `String`. A construction under another holder, such as a call-form variant of a generic union, keeps its earlier diagnostics (`GenericEvidenceSetTests`). §3.3.1.
- **A construction refused for sibling aliases only with the type a read gives another `let` is judged as if that type were written on the `let` (#1473).** With `Gu(e: List<UserId>)`, `let e = []; let x = Gu(e); let q = LQ { A: [o], B: e, C: 1, D: "s" };` over `shape LQ<K, V> { A: List<K>, B: List<K>, C: V, D: V }` gave the `TRULIC2115` at `"s"` alone. It now also gives the `TRULIC2093` at `e`, as `let e: List<UserId> = [];` does. Read by `Glq1(q: LQ<OrderId, RoomId>)`, it no longer gives a `TRULIC2146` at `q`; inside `P2 { A: LQ { … }, B: LQ { …, B: e, C: 1, D: "s" }, C: [] }` read as a `P2<LQ<OrderId, RoomId>, Integer>`, the `TRULIC2115` at `"s"` names `Integer`, not `RoomId`; and `[LQ { A: [o], B: [o], C: r, D: r }, LQ { A: [o], B: e, C: f, D: f }]` gives the `TRULIC2093` beside its `TRULIC2121`, where it gave the `TRULIC2121` alone. The `TRULIC2093` names `OrderId` and `UserId` in field order, where it named them in the order of the uses of `e`. The same holds where the other evidence is also a `let` that a read types: `let a1 = []; let z = Gli(a1); let e = []; let x = Gu(e); let q = LQ { A: a1, B: e, C: 1, D: "s" }; return Glq1(q) + x + z;` with `Gli(e: List<OrderId>)` now names `Integer` at `"s"`, where it named `RoomId`, and in a list read as a `List<LQ<OrderId, RoomId>>` beside `LQ { A: [o], B: [o], C: r, D: r }`, `LQ { A: a1, B: e, C: f, D: f }` now also gives the `TRULIC2147` at each `f`, in either order of the elements. Only a `let` that gives the construction its evidence at a type parameter is typed this way: a `let` read in a call argument, or in a list at a parameter with no sibling pair, keeps the refusals that its own construction's peers give. The `let`'s own value keeps its earlier diagnostics, and a read whose type forms no sibling pair with the construction's other evidence types nothing this way. A brace variant is judged the same way, and its `[]` field keeps the TRULIC2157 of the annotated program: `let e = None; let x = Guo(e); let q = UO.Two { A: Some(o), B: e, C: [] };` over `union UO<K> { Two(A: Option<K>, B: Option<K>, C: List<K>) }` now gives the TRULIC2157 at `[]` beside the TRULIC2093 at `e` (`ReadTypedLetEvidenceTests`). §3.3.1.
- **A `let` whose uses give two sibling aliases takes the type of its first slot, wherever the slot stands, and is judged as if that type were written on it (#1473).** With `Gu(e: List<UserId>)` and `shape LQ<K, V> { A: List<K>, B: List<K>, C: V, D: V }`, `let e = []; let q = LQ { A: [o], B: e, C: 1, D: "s" }; return Glq1(q) + Gu(e);` gave three diagnostics, a `TRULIC2115` at `"s"`, a `TRULIC2146` at `q` and a `TRULIC2093` at `e` in `Gu(e)`. It now gives the two of `let e: List<UserId> = [];`, the `TRULIC2115` and a `TRULIC2093` at `e` in `B: e`, as the form with the read first does; `LQ { A: [o], B: e, C: Gu(e), D: 2 }` now reports at `B: e` too, in either order of the fields. A slot (a parameter, a field declared at a fixed type, a `return`) types the `let` before a peer (another field at the same type parameter, an `add` item, an `==` operand), so `e.add(o)` beside `Gu(e)` gives the `TRULIC2147` at `o`, before or after the read. With no slot the first peer types it: `let g = []; let q0 = LQ { A: [u], B: g, C: 1, D: 2 }; let q = LQ { A: [o], B: g, C: 1, D: "s" };` now gives the `TRULIC2093` at `g` in `q` beside the `TRULIC2115`, where it gave the `TRULIC2115` alone. The first peer in source order types it, also where that peer has a type only once another `let` is typed: in `let g0 = []; let x0 = Gu(g0); let g1 = []; let a1 = LQ { A: g0, B: g1, C: 1, D: 2 }; let c1 = LQ { A: [o], B: g1, C: 1, D: 2 };` `g1` is a `List<UserId>` and the `TRULIC2093` is at `g1` in `c1`, where the later `[o]` typed it. The same holds where that construction is a field of another (`W { X: LQ { A: g0, B: g1, … } }`) or takes its instance from a sibling field at any depth (`P2 { A: LQ { A: g0, … }, B: LQ { B: g1, … }, C: [1] }`, also when a read of the outer `let` types it), or the peer is read through another `let` of the chain (`let h = g1;`). `let`s that wait for each other's types are typed one at a time, each from the first peer in source order that has a type without them, and the others then follow their own first peers. A `let` whose value holds such a waiting use is typed after it. Two reads at sibling types now refuse the later one as the program with the first read's type written does (`` `e` cannot land at `List<OrderId>` ``), and every later use that disagrees is reported, not only the first. A chain `let a = []; let e = a;` is one `let`: its uses type `a`, so `let x = Gu(e); let q = LQ { A: [o], B: a, … }` gives one `TRULIC2093` at `a` in `B: a` and nothing at `let e = a`, and uses at two types that are not siblings give the one `TRULIC2157` at `[]` that a single `let` gives. A `forall` binding keeps its own rule (§3.15.8). §3.15.3, §3.3.1 (`ReadTypedLetEvidenceTests`).
- **A value of one instance of a generic union fills no slot of another (#1473).** With `union Opt2<T> { Has(V: T), Nil }` and `Gou(q: Opt2<UserId>)`, `let e: Opt2<Boolean> = Opt2.Has(true); return Gou(e);` passed analysis and failed in the generated C# (`TRULIC0001`, CS1503); it is now `TRULIC2146` at `e`, as a value of another instance of a generic shape is. So is an `==` between two instances, which failed in C# the same way, and an `if` whose branches give two instances, which was `TRULIC2115` (`GenericLetTypeTests`). §3.15, §3.3.
- **A `let` that a read types gives a construction its instance also from a `Some` or a branch result that a field holds (#1473).** With `Go2(e: List<OrderId>)` and `shape OQ<K, V> { A: Option<K>, B: Option<K>, C: V, D: V }`, `let a1 = []; let z = Go2(a1); let q = OQ { A: Some(a1), B: Some([o]), C: 1, D: 2 };` gave a TRULIC2157 "cannot infer `K` of `OQ`", and so did `B: None` and `LQ { A: if (b) { a1 } else { a1 }, B: [o], … }`. Each now infers the instance of the program with `let a1: List<OrderId> = [];`, so read by `Glq1(q: LQ<OrderId, RoomId>)` the `if` form gives that program's TRULIC2146 at `q`. A construction that only a later round can infer, once the read has pinned its `let`, is judged as the program with that type written, so a reader of its own `let` no longer gives it the reader's instance; the same holds with no sibling pair, as in `LQ { A: a1, B: e, C: 1, D: "s" }` after `Go2(a1)` and `Gb(e: List<Boolean>)`, which now also gives the TRULIC2115 at `"s"` and the TRULIC2146 at `Glq1(q)`. The first-evidence rule is unchanged: a field whose join is the parameter itself, or a leading `None`, still leaves its parameter unpinned (TRULIC2157), as in `Pair { A: if (b) { o } else { n }, B: n }` and in `Tri { A: if (b) { o } else { n }, B: n, C: if (b) { e } else { e } }` after `Gio(e)`. With a second late `let`, `LQ { A: a1, B: if (b) { e } else { e }, … }` and `OQ { A: Some(a1), B: Some(e), … }` after `Gu(e)` now give the TRULIC2093 of their annotated programs (`ReadTypedLetEvidenceTests`). §3.3.1.
- **A construction refused for sibling aliases still takes part in the join of a list, `if`, `match`, `table` or open map literal that no slot types (#1473).** `let q = [Quad { A: o, B: o, C: r, D: r }, Quad { A: o, B: u, C: f, D: f }];` gave the `TRULIC2093` alone. It now also gives the `TRULIC2121` that names `Quad<OrderId, RoomId>` and `Quad<OrderId, FloorId>`, as the program with `B: o` does; the same holds for the `TRULIC2146` of an `if`, `match` or `table` and the `TRULIC2157` of a map, also where every result is refused, and a join refusal between two other results is no longer hidden, nor a slot refusal in one result of an inner `if` or `table` whose results disagree, also where one of them is the refused construction. `[[Quad { A: o, B: o, C: r, D: r }], [Quad { A: o, B: u, C: r, D: r }]]` no longer gives a `TRULIC2121` that names `List<Quad>`, because its control builds; likewise `[Map { "a": [Quad { A: o, B: u, C: r, D: r }] }, Map { "a": [Quad { A: o, B: o, C: r, D: r }] }]` gives no `TRULIC2121` that names `Map<String, List<Quad>>`, and the same two maps as the results of an `if` give the `TRULIC2093`, not a `TRULIC2147` at `u`. The parameter with the sibling pair matches any type, also inside a list, `Some` or open map literal result, so `[Quad { A: u, B: u, C: r, D: r }, Quad { A: o, B: u, C: r, D: r }]` and `[[Quad { A: u, B: u, C: r, D: r }], [Quad { A: o, B: u, C: r, D: r }]]` give the `TRULIC2093` alone in either field order. A `[]` or `None` result, or one whose type is still open, lands at the other results' type only where they agree, and has none where they do not, so `[[Quad { A: o, B: u, C: r, D: r }], [Quad { A: o, B: u, C: f, D: f }], []]` gives the control's `TRULIC2157` at `[]`. Where it lands it reports nothing of its own, read or unread, so `[[Quad { A: o, B: u, C: r, D: r }], [Quad { A: o, B: o, C: r, D: r }], []]`, whose control builds, gives the `TRULIC2093` alone, where it also gave a `TRULIC2157` at `[]`. A read of the `let` otherwise keeps its earlier diagnostics, also where the results of an `if`, `match` or `table` hold the refused constructions in a list or `Some`, and where that merge sits in a list or `Some` that is the `let`'s value, such as `[if (b) { … } else { … }]` (`UnreadMergeTests`, `GenericEvidenceSetTests`). A list, `Some` or branch result whose own join is refused gives the outer join no type, as in the control, so `[[Quad { A: o, B: u, C: r, D: r }, Quad { A: o, B: u, C: f, D: f }], [Quad { A: o, B: u, C: r, D: r }]]` gives the inner list's `TRULIC2121` alone, where it also gave one naming `List<Quad>`, and `[Some(if (b) { … } else { … }), Some(…)]` gives the `if`'s `TRULIC2146` alone. §3.3.1.
  - The same holds where an `if`, `match` or `table` has an empty result (`[]`, `None`, `[[]]`) beside results that are all refused, disagree, and are held in lists or `Some`s, and where the merge, with or without such an empty result, is held in one of these: a map value, alone or beside another entry; a field of a generic shape or of a brace variant, declared at `T`, or at a list, `Option` or map of `T` with results of that container, bare or in a list, a `Some`, a map or another construction, alone, or beside a bare refused construction or an unrefused one held the same way, in either order; an element of a list, a `Some` payload or an element of a list of `Some`s, beside an empty result; and a field of a construction in a list, a map or a `Some` (`AnInnerMergeInAHolder_JoinsAsItsControl`, `ARefusedJoinInAFieldBesideAnother_JoinsAsItsControl`). With `R` for `Quad { A: o, B: u, C: r, D: r }` and `RF` for `Quad { A: o, B: u, C: f, D: f }`, `if (b) { [[R]] } else { if (o == o) { [[RF]] } else { [[]] } }` now gives the control's `TRULIC2146`, where it gave the `TRULIC2093`s alone; `Map { "a": if (b) { R } else { RF } }` gives the `TRULIC2157` at the `if` and `W { X: if (b) { R } else { RF } }` the one at `W`; `match n { 1 => Some(R), 2 => Some(RF), _ => None }` also gives the `TRULIC2157` at `None`; and `match n { 1 => [Some(if (b) { R } else { RF })], _ => [] }` gives the `TRULIC2157` at the `if`, where it gave a `TRULIC2146` at `RF` that named the branches of the `match`. `[Map { "a": [R] }, Map { }]` now gives the control's `TRULIC2157` at `Map { }`. `W2 { X: R, Y: if (b) { R } else { RF } }` with `shape W2<T> { X: T, Y: T }`, and the same with a `match`, now give the control's `TRULIC2147` at each `f`, where they gave a `TRULIC2157` "cannot infer `T` of `W2`" that neither the control nor the earlier compiler gave; `P2 { A: R, B: if (b) { R } else { RF }, C: [1] }` does the same. `Opt2.Has { V: if (b) { R } else { RF } }` and `W { X: Map { "a": if (b) { R } else { RF } } }` now give the control's `TRULIC2157` at `Opt2.Has` and at `W`, where they gave the branch's own refusal at the `if`. `[W { X: if … }]`, `W { X: [if …] }`, `W { X: Some(if …) }`, `W { X: W { X: if … } }` and `Map { "a": W { X: if … } }` now give the control's `TRULIC2157` at `W`, where they gave the `TRULIC2093`s alone, and `W { X: match n { 1 => [R], 2 => [RF], _ => [] } }` gives it there in place of one at `[]`, also with `None` or a `table`, and inside a list.
  - A read of such a map now gives its control's output also where the map is in a list, a `Some` or a `match` result, or is read twice at one type. Read by `G(q: Quad<OrderId, RoomId>)`, `let m = Map { "a": [R], "b": [RF] }; return G(m);` gives the control's `TRULIC2157` at the map, where it gave a `TRULIC2147` for a `Map<String, List<Quad>>` at the slot, and `G(m) + G(m)` gives it in place of that `TRULIC2147` at each slot. With `Gl(q: List<Quad<OrderId, RoomId>>)` and `Go(q: Option<Quad<OrderId, RoomId>>)`, `let m = [Map { "a": [R], "b": [RF] }]; return Gl(m);`, `let m = Some(Map { "a": [R], "b": [RF] }); return Go(m);` and the same with `Some(R)` and `Some(RF)` values now give the control's `TRULIC2157` at the map, where they gave the `TRULIC2093`s alone. `let m = match n { 1 => Map { "a": [R], "b": [RF] }, _ => Map { } }; return G(m);` gives the control's `TRULIC2157` at the first map and its `TRULIC2147` for a `Map` at the slot, where it gave a `TRULIC2147` for a `Map<String, List<Quad>>` at the first map (`UnreadMergeTests`).
  - Known limits (#1473). A value whose parts have no common type records no partial type, so the member check of a later use is skipped: `m.Nope` after `let m = [R, OK];`, with `OK` for `Quad { A: o, B: o, C: r, D: r }`, reports nothing where its control reports `TRULIC2123`, and so do `Map { "a": R }`, `[Some(R), Some(OK)]`, `if (b) { R } else { OK }`, `[[R], [OK]]`, `Map { "a": [R], "b": [OK] }` and a refused construction alone, `let m = R; return m.Nope;`, and so does a member read off a refused construction anywhere in a field beside an unread merge, also at a written type, in a list, a `Some`, a map, a construction or a branch, as in `WN { X: if (b) { R } else { RF }, N: [R.Nope] }` with `shape WN<T> { X: T, N: List<Quad<OrderId, RoomId>> }`, where the `TRULIC2093`s stand alone (`AFieldWithATypelessItem_KeepsTheUnpinnedNoteAway`). A `let` over `[R]` records `List<Quad>`, and its member check runs. A map whose values the control refuses is read as its control only by one slot that reads its own `let`: `let c = m; return G(c);` and `G(m) + Gml(m)` also give a `TRULIC2147` for a `Map<String, List<Quad>>`. A `Some` of a merge with an empty result beside `None`, in a `let` that the root names elsewhere, as in `let q = match n { 1 => Some(match n { 1 => [R], 2 => [RF], _ => [] }), _ => None }; let z = q;`, misses the control's `TRULIC2157` at that `None`. Where an earlier field pins the instance, the `TRULIC2147` at a list or `Some` result names the construction's partial instance (`List<Quad>`), where the control names `List<Quad<OrderId, RoomId>>`. A field that holds a refused construction in a list, a `Some`, a map or a construction pins nothing: beside it, as in `W2 { X: [if (b) { R } else { RF }], Y: [R] }` or `W2 { X: [R], Y: if (b) { [R] } else { [RF] } }`, the `TRULIC2093`s stand alone where the control gives a `TRULIC2147` at each `f`; so do a list or map that holds the merge after a field that pins the instance (`WL { X: R, L: [if (b) { R } else { RF }] }` with `shape WL<T> { X: T, L: List<T> }`) and a map of refused constructions there (`WM { X: R, M: Map { "a": R, "b": RF } }`), and such a list or map before it (`WL { L: [if …], X: R }`) misses the control's `TRULIC2157`, as does a field at a list, `Option` or map of `T` that holds a merge of such values in that container, alone or first (`WL { L: [if (b) { [R] } else { [RF] }], X: [OK] }`). A merge whose results are generic constructions around refused ones (`if (b) { W { X: R } } else { W { X: RF } }`, `[W { X: R }, W { X: RF }]`) gives the `TRULIC2093`s alone, where the control gives a `TRULIC2146`, `TRULIC2121` or `TRULIC2157`. A refused merge that is both in a construction's field and in another merge's result joins as before item 7: `W { X: if (b) { [if (b) { R } else { RF }] } else { [] } }` gives the `TRULIC2157` at `[]`, and `match n { 1 => [W { X: if … }], _ => [] }`, `if (b) { Some(W { X: if … }) } else { None }` and `match n { 1 => W { X: if … }, _ => W { X: R } }` give the `TRULIC2093`s alone, where the control gives the `TRULIC2157` at `W`; so does a field around a merge whose result is a merge, a list of two disagreeing refused constructions or a map of them (`W { X: if (b) { if (b) { [R] } else { [RF] } } else { [] } }`, `W { X: [R, RF] }`); and a construction with such a field, or with any field that has no type for a sibling refusal in it, or a type that leaves a parameter open, as `if (b) { [R] } else { [] }`, joins as before also beside a field whose join its control refuses: with `IL` for `if (b) { [R] } else { [RF] }` and `NL` for `if (b) { [if (b) { R } else { RF }] } else { [] }`, `W2 { X: NL, Y: IL }` and `W2 { X: if (b) { [R, RF] } else { [] }, Y: IL }` give the `TRULIC2157` at `[]`, and `W2 { X: IL, Y: NL }` and `W2 { X: IL, Y: if (b) { [R, RF] } else { [] } }` give the `TRULIC2093`s alone, where the control gives the `TRULIC2157` at `W2` or the `TRULIC2121` at the list. Other merges in the statement still give their control's output: `Map { "a": if (b) { R } else { RF }, "b": if (b) { W { X: if … } } else { W { X: R } } }` gives the control's `TRULIC2157` at the first `if` and misses the one at the nested merge's `W` (`ANestedMerge_JoinsAsItsControlOrAsBefore`). A field at a list, `Option` or map of `T` that is a branch of values outside that container joins as before and gives the `TRULIC2093`s alone, where the control gives a `TRULIC2147` at each result; each result counts by its type, so with `let a = [OK];`, `WL { L: if (b) { a } else { [RF] }, X: OK }` gives the control's `TRULIC2157`, and a result of another type (`if (b) { if (b) { R } else { R } } else { [RF] }`) makes the field one of these: `WL { L: if (b) { R } else { RF }, X: OK }`, the same after `X`, and `U3.Three { X: OK, L: if (b) { R } else { RF } }` over `union U3<T> { Three(X: T, L: List<T>), None3 }`. A brace variant around a merge, as a field before the one that pins the instance, gives a `TRULIC2157` at the merge ("the branches of this `if` share no type") where the control gives it at the construction: `WU { U: U5.Five { L: if (b) { [R] } else { [RF] } }, X: OK }` over `shape WU<T> { X: T, U: U5<T> }`, a declaration that also gives `TRULIC2052` at `U` on its own (no boundary parser is generated for a field at `U5<T>`). A member read straight off a merge, or off a construction or map that holds one in a field or entry, bare or in a list, a `Some`, a map or another construction, takes the merge, and its results and what they hold, as read, as before, and so does one off a map of refused constructions held there: `W { X: if (b) { R } else { RF } }.X` and `W { X: Map { "a": R, "b": RF } }.X` miss the control's `TRULIC2123`, `W { X: if … }.X.C` gives it at `C`, and `W2 { X: R, Y: if (b) { R } else { RF } }.X.C` gives a `TRULIC2123` at `C` where the control gives a `TRULIC2147` at each `f`. Such a read also misses an empty result's refusal: `(match n { 1 => [R], 2 => [RF], _ => [] }).Length` gives the `TRULIC2146` alone, where the control also gives the `TRULIC2157` at `[]`; and `Map { "a": if (b) { R } else { RF } }.filter(kv => true)` gives the `TRULIC2157` at the `if` and misses the control's at `kv`, as `(NL).map(x => 1)` and `[NL].map(x => 1)` give the control's `TRULIC2157`s at the inner `if` and at `[]` and miss its one at `x`. A holder in a list, in a callback or at a method's receiver is not read straight off, and gives its control's output: `[W { X: if … }].Length` gives the `TRULIC2157` at `W` (`AMemberReadOffAnUnreadHolder_KeepsItsType`).
- **A join refusal and a refusal of a value whose type and slot are both known no longer hide each other (#1473).** `let q = [Quad { A: o, B: o, C: 1, D: 2 }, Quad { A: o, B: o, C: "x", D: f }];` gave the `TRULIC2121` alone; it now also gives the `TRULIC2115` at `f`, as `let q = Quad { A: o, B: o, C: "x", D: f };` does. The same holds for an `if`, `match` or `table` and its branch refusal (`TRULIC2146`, `TRULIC2147` or `TRULIC2115`), for a refusal in another result, since each result is judged as it stands alone, whatever the other's error (`D: "s"` beside it keeps its `TRULIC2115`) and elsewhere in the statement (`W { X: [[…, …], [Quad { …, D: f }]] }`). A map whose values have no common type gives its `TRULIC2157` beside the `TRULIC2115`, where it gave only the `TRULIC2115` (`UnreadMergeTests`). §3.3.1, §3.6, §3.15.
- **A qualified read of a private type's example is refused in analysis (#1441).** Where `Audit.Lib` declares `private shape Item` with `example One`, `L.Item.One.Part` and `Audit.Lib.Item.One` in another module passed analysis and failed in the host (`CS0103`). Each is now `TRULIC2176`, as `L.Item { … }` already was (`PrivateDeclarationTests`, `probes/1441-a-qualified-read-of-a-private-example`). A public type's example reads the same way and runs (`CrossModuleNamePinTests`).
- **A rejection owner behind a qualifier whose import leaves it out stays refused when another import brings it in (#1458).** Under `import P.Lib as A { E }` and `import P.Lib as L { Other }`, `rejects L.E.Low` in a function's clause, a check or a fact's check was accepted. It is now `TRULIC2001`, in either import order, as it is with no second import (`SelectiveRejectionReferenceTests`, `probes/1458-a-hiding-qualifier-names-no-clause-owner`).
- **Two imports of one module that list the same declaration no longer conflict.** `import P.Lib as L { E }` beside `import P.Lib as A { E }` was `TRULIC2003 Imported type 'E' conflicts with an existing declaration`. Both now bind the one `P.Lib.E`, bare and under each qualifier, and a function listed twice does the same (`CrossModuleNamePinTests.TwoImportsOfOneModule_ThatListTheSameDeclaration_BringItOnce`).
- **Pins for #1210 and #1457.** `L.Item.Ex`, `L.Item { Total: n }` and `L.Item.Ex.Total` under `import Lib.Items as L { LibTotal }` build and run, and a public error owns a bare channel over a private namesake in both import orders, for `rejects E` and `rejects E.Low` (`CrossModuleNamePinTests`).

- **A handling-form arm that names a case of the success value compiles and runs (#1374).** Over `pure Risky(s: String): Status  rejects L`, the arm `Status.Empty => "-"` beside `v => …` and `L.Bad => …` passed analysis and failed in the host (`CS9135`), and so did the case bare (`CS0103`), under the module qualifier (`L.Status.Empty`), through an alias of the union, as a record pattern, nested in a payload, as a member of an enum (`Web`, `L.Channel.Web` over `enum Channel`), or where the success type renames an error (`Alias.Other` over `type Alias: Fault`, also two aliases away). The rewrite now qualifies each success arm as a `match` over the success type does; it qualified every arm against the error union. A name a case binds, in any `match`, now keeps the type its union declares where the module declares a type of the same name: `Full(t) => match t { Loud => … }` failed in the host (`CS0029`), and `Full f => match f { Full(t) => Name(t) … }`, with a library's `Name(t: Tone)`, drew a false `TRULIC2147` ("a value of type `Gq.App.Tone` cannot fill the `Gq.Lib.Tone` slot").
- **A stored map of one scalar at a map slot of another scalar is refused in analysis, as a stored list is (#1374).** `pure Widen(m: Map<String, Integer>): Map<String, Decimal> { return m; }` passed analysis and stopped in the host (`TRULIC0001`, "cannot convert from 'TrulicMap<string, long>' to 'TrulicMap<string, decimal>'"). So did a map key of another scalar, a `Map<String, Count>` over `type Count: Integer` at a `Map<String, Decimal>`, and a map inside a list or an `Option`, at a return, an argument, a record field, a case payload, an annotated `let` and a verify row's input. So did the same value as an entry of a map literal (`Map { "a": m }`), as a field of a generic record (`Box { V: m }` at a `Box<Map<String, Decimal>>`, and in a `with`), through an alias over an `Option` on either side, and a scalar at a map slot (`return n;` at a `Map<String, Integer>`). Each is now `TRULIC2115` at the value, and the message names the key or the value that does not convert, or says that the scalar is not a map (`StoredContainerScalarGridTests`). A map entry or a generic record field of the wrong scalar now gets the slot owner's `TRULIC2115`, as a list element does, where some got `TRULIC2076` before, and an integer entry past the range (`Map { "a": 99999999999999999999 }`) is now `TRULIC2054`, where it was the host's CS1021. A `Map<String, Count>` still converts to a `Map<String, Integer>`, and a verify row still compares two maps of different numbers after it converts each entry. A verify row whose expectation is a stored list or map of a narrower number at an alias over a container now compiles, where it was the host's CS0029.
- **BREAKING: A bare `reject` in a function with no `rejects` clause, and a rejection head written as a call on a value, are refused in analysis (#1374).** Beside `error E { Bad }`, `pure Pick(n: Integer): Integer { if (n == 7) { reject Bad; } return n; }` passed analysis and stopped in the host (`TRULIC0001`, "The name 'Bad' does not exist in the current context"), as did `reject Worse;`, `reject Worse("m");` and `reject Worse(n);` over an alias's or a record's `Worse`. With no clause there is no channel, so a bare name or a call to a member is now `TRULIC3004` at the head, and its help names the clause to declare; a name nothing declares, which was `TRULIC2157`, is `TRULIC3004` too. A call to a function the module calls bare stays that call. `check n != 7 rejects n.Worse()` with no function `Worse` stopped in the host (`CS1061`) in a function's, a command's or an alias's check (`value.Worse()`), and `reject n.Worse();` drew `TRULIC2157`; each is now `TRULIC2002`, as `let x = n.Worse();` is, and as a record's check already was. BREAKING: a check head that calls a member Trulic does not declare, such as `n.ToString()`, `n.GetHashCode()` or an alias's `value.ToString()`, built and threw the value's text; it is now `TRULIC2002` too, so write a rejection member instead. A call to an alias's constructor (`reject Copy(e);` over `type Copy: E`) stays that call, bare or qualified, also when another module's private alias rejects with that name, and a call that names only another module's private function is `TRULIC2176`, as in a check. `reject Code.Worse("x");` and `reject Account.Worse("x");` in a function with no clause, local or behind an import, stopped in the host (`CS1955`); each now throws `Worse`, as the check form does, and the message is not kept. A head written with its owner, a braced head and a value are otherwise unchanged. §4.2.
- **An imported module's private function no longer takes the name of another imported module's public function, alias or union case, or of an intrinsic member (#1374).** Where `P.A` declares `private pure F(x: Integer): String` and `P.B` declares `pure F(x: Integer): Integer`, a module that imports both, in either order, drew a false `TRULIC2157` ("`F` names nothing callable here") on `return F(n);`, `let v = F(n); return v + 1;`, `n.F()`, a `match F(n)` and a check that calls `F`; an emitting private `F` drew a false `TRULIC2139` in an `if` branch and `TRULIC2141` in a check. Beside a public `type F: Integer`, `return F(n);` drew a false `TRULIC2176`, and so did a `match F(n)` over a checked `type F`. Beside `union Figure { F(R: Integer)  Dot }`, `return F(n);` drew a false `TRULIC2147` ("A value of type `Integer` cannot fill the `Figure` slot"), `let v = F(n); return v;` a false `TRULIC2176` with it, and `match F(n)` a false `TRULIC2176`. A private `Length(s: String): Integer` made `s.Length()` say a function `Length` takes the receiver, and withheld the `trulic compile fix` that drops the parentheses. An imported private function now yields its name to a public declaration of another imported module and to an intrinsic member, as a private type does; alone, a call of it stays one `TRULIC2176` at the call, bare, qualified or on a value, with no `TRULIC2115` or `TRULIC2117` from its return type. The call graph that the generated documentation's calls and callers, extern taint and mutation equivalence read names the public function too, and a function an import's list leaves out no longer takes a bare call there either: with `import P.A { G }` beside `import P.B`, where both declare `F`, `F(n)` drew its edge to `P.A.F`, so `docs.json` named the wrong callee and taint missed an extern `P.B.F`. `PrivateFunctionNamesakeGridTests` crosses the kind of private function with the public declaration, the call shape, the import shape and both orders of the files.
- **BREAKING: The check of a function with no `rejects` clause compiles when it names an alias's or a record's rejection bare (#1374).** Beside `type Code: Integer  check value > 0 rejects Worse`, `pure Pick(n: Integer): Integer  check n != 7 rejects Worse` passed analysis and stopped in the host (`TRULIC0001`, "The name 'Worse' does not exist in the current context"). The bare name now names `Code.Worse`, as the qualified head does, also when `Code` is imported. A head that writes a message, `Worse("x")` or `Code.Worse("x")`, compiles too, in a function's check and in an alias's or a record's check; the message is not kept. When two aliases or records declare the name, the head is `TRULIC2170` and names both. An owner that is private to another module is `TRULIC2176`, bare or qualified, also under another `rejects` clause, where a private error or union written as the owner (`check n != 7 rejects L.PE.Bad` under `rejects Other`) was a `TRULIC3004` that named the private type. A bare call stays a call to the function the module calls by that name, also through `import … as F`; another module's private function is no such function, so beside an alias the head names the alias's rejection, and alone it is `TRULIC2176`. Braces on an alias's or a record's rejection, `Code.Worse { … }` or `Worse {}`, are `TRULIC2172` in a check, a `reject` (also with no clause) and a function's verify row whose clause carries it; the other braced forms already failed (`TRULIC2001`, or in the host). An alias's verify row with braces stays `TRULIC2004`. An owner private to another module is `TRULIC2176` in a clause-free `reject` too. Two parts break modules that built: (1) under a function's `rejects Code.Worse`, the qualified braced head `Code.Worse { Foo: 1 }` or `Code.Worse {}` in a check or a `reject`, or `Code.Worse {}` in a verify row, built with its braces dropped, and is now `TRULIC2172`: write `Code.Worse`. (2) An alias's, a record's or an entity's inline rejection named like a function of an `import … as F` is now `TRULIC2003`, as for a plain import: `type Mine: Integer  check value > 0 rejects Worse` beside `import Test.Fn as F`, whose `Worse` is a function, built before; rename the rejection, or leave the function out of the import's list. See [§4.2](docs/language-reference.md#42-signature--return-types).
- **A case written through a `Variants` holder, or through a type named `Variants`, builds and matches; an enum member written through a holder is refused (#1374).** Over a library's `type Variants: Status`, the arms `L.Variants.Full(v) =>` and `L.Variants.Full { N: v } =>`, and `Variants.Full(v) =>` under `import … { Variants, Make }`, passed analysis and failed in the host (`CS0246`). So did a local `type Variants: Box<String>` with `Variants.Empty =>` (`CS0426`), and an arm or `table` row that wrote a holder under a module qualifier, after an alias, over a generic union or over an owner an import list leaves out: `L.Status.Variants.Full(v)`, `LStatus.Variants.Empty`, `L.Box.Variants.Full(v)` over a `Box<String>`, `Status.Variants.Empty` under `import Gq.Lib { Make }`. A handling form's arm `L.Fault.Variants.Bad` or `Fault.Variants.Bad` failed in the host too (`CS0103`). Each now matches the case the path names as written, and drops the holder only where that names no case (`VariantsHolderGridTests`). Beside a local `union L` or `error L`, `L.Variants.Active` over a library's `type Variants` is that library's case in a transition target, a row of facts and a handling form's arm; before, it was read as a case of the local `L` (`TRULIC2006`, `TRULIC2098`). A row of facts through a library's alias, `[M.L.Tick]` over `type L: Ev`, folds through the group of `Ev`, also beside a local `union L` (`TRULIC2099` before). An enum holds no `Variants`: `Color.Variants.Red` passed analysis and failed in the host (`CS0117`, or `CS0426` in a pattern) in every position, also followed by a member (`Color.Variants.Red.Text`). It is now `TRULIC2002`, with the help "Write 'Color.Red'". A field path through such a spelling keeps its reading: beside `enum Color`, a shape's check `Color.Variants.Red > 0` over a field `Color` of a record type with a field `Variants` was typed as the enum member, so the check's proof was refused and the build failed; it now types as the field path. Over an enum with a member named `Variants`, `Mode.Variants.Other` read as `Mode.Other` and failed in the host (`CS0176`) or, in a pattern, ran as `Mode.Other`; it is now `TRULIC2123`, as `Mode.Other.Variants` is.
- **BREAKING: The `Message` of a rejection whose check states none is refused (#1374).** `Point.Low.Message.Text`, where `Point`'s check `rejects Low` states no message, built and threw when it ran; a rejection carries the message its check states, so it is now `TRULIC2123` at `Message` (`CaseOwnerPathGridTests`).
- **A case path with a segment that names nothing is refused as a pattern, as it is as a value; an enum's case through a library's alias builds (#1374).** Over `enum Color { Red  Blue }`, the arm `Color.Nope.Red => s` passed analysis and failed in the host (`CS0426`), and so did `Status.Nope.Empty`, `Color.Nope.Nope.Red`, `Status.Nope.Full(v)` and `Color.Red.Nope` in a `match` arm, an arm in `Some(…)`, a `table` row and an arm of the handling form, over a union, an enum, an error, a generic union, an alias of each, and each under a module qualifier. A segment after a declared type that is none of its cases, nested types, functions, examples or the rejections its alias or record checks declare now names nothing, also after a shape or an entity (`Point.Nope.Text`, `Point.Text`, `Holder.Nope.Count =>`), each of which failed in the host: `TRULIC2157` "`Color.Nope.Red` names nothing here", in a pattern and in a value, where the message was "the type of `Color.Nope.Red` cannot be inferred here". The two-segment forms read the same way: `Color.Bleu`, `Status.Nope` and `Point.Nope` are "names nothing here", and a call `Status.Fulll("a")` is "names nothing callable here", where each was "the type of … cannot be inferred here". A rejection read through an alias, `Acct.Negative.Text` over `type Acct: Account` or `L.Alias.Low.Text`, failed in the host and now runs as the declaring owner's. `Code.Low.Message.Text` and `Code.Low.Message.Length.Text` run, while `Point.Low.X.Text` is `TRULIC2123` at `X`. As a value, `Code.Variants.Low.Text` is `TRULIC2002` with the help "Write 'Code.Low.Text'". A comparison's operand reads a case's members as a value does: `> Color.Red.Nope.Text =>` is `TRULIC2123` at `Nope`. A record's field named like a rejection's owner whose type lacks the member reads the rejection in the record's check: `Acct.Negative.Text` over a field `Acct: Acct`, which failed in the host, is the text of `Account.Negative`. A segment after a case reads a member of its value, so `Color.Red.Nope =>` and `Color.Red.Text.Nope =>` are `TRULIC2123` at `Nope`, as the value is; `Mode.Other.Variants =>` over an enum with a member `Variants` is too, where it failed in the host (`CS0176`). A pattern that reads an intrinsic off a case, such as `Color.Red.Text =>` or `Color.Red.Length =>` over a `Color`, failed in the host too; it is a value, not a case, and is now `TRULIC2131`, as it was over a `String`. Under a module qualifier, `return L.LColor.Empty;` over a library's `type LColor: Color`, and `L.Variants.Empty` over its `type Variants: Color`, passed analysis and failed in the host (`CS0117`, `CS0103`); each now builds the enum's case, as `L.LStatus.Empty` builds a union's, and so does a member read after it, `L.LColor.Empty.Text`, also through a selective import or a local alias. A later member no longer hides one a case lacks: `return LColor.Red.Value.Text;` and `Color.Red.Nope.Text` passed analysis and failed in the host, and are now `TRULIC2123` at `Value` and `Nope`, as `LColor.Red.Value` is. Over `union Box<T>`, `return Box.Empty.Text;` failed in the host (`CS0305`); nothing pins its `T`, so it is `TRULIC2157`, as `Box.Empty` is, and `Box<String>.Empty.Text` runs (`CaseOwnerPathGridTests`).
- **BREAKING: A module qualifier spelled like a local union qualifies `Alias.Variants.Case` in a pattern, as it already did in a value (#1374).** Under `import Gq.Lib as L`, with or without an import list, beside a local `union L { Full(N: String)  Empty }`, where `Gq.Lib` declares `type Variants: Status`, the arm `L.Variants.Full(v) =>` matched the local union's case. It now names the library's `Variants`, as the value `L.Variants.Full(s)` already did, and is `TRULIC2098`; the message names the cause and the fix: "'L.Variants' names 'Gq.Lib.Variants' through the module alias 'L'; write 'L.Full' or 'Full'". A value gets the same words under `TRULIC2099`. The same holds for an alias named like the union, `import Gq.Lib as Status`.
- **BREAKING: An unknown kind through any alias of a handling form's error, local or imported, qualified or not, is refused (#1374).** In a handling form over a call that rejects `Fault`, the arms `L.Variants.Nope` and `L.Alias.Nope` over a library's `type Variants: Fault` or `type Alias: Fault`, `Variants.Nope` under `import Gq.Lib { Fault, Variants, Parse }`, and `Variants.Nope` or `Alias.Nope` over a local `type Variants: Fault` or `type Alias: Fault` matched the success value. Each failed in the host or, after `v => v`, ran. Each is now `TRULIC2100`, as `L.Fault.Nope` is.
- **An imported module's private type no longer takes a public type's name or answers a case name (#1374).** With `import P.D` before `import P.L { Fault }`, where `P.D` declares `private error Fault { Other }` and `P.L` declares `error Fault { Bad Worse }`, a transition's `check n != 7 rejects Fault.Worse`, a function's `rejects Fault`, a record's `check … rejects Fault.Worse` and their rows drew a false `TRULIC3004` ("'Fault' declares: Other") or `TRULIC2176`. `rejects Lx.Fault.Worse` under `import P.L as Lx`, `reject Fault.Worse` beside a private union, and a `table (f) { (Bad) => 1  (Worse) => 2 }` over the public error passed analysis and then stopped in the host (`TRULIC0001`). A private error, union, alias or record that declares a case, under any type name, also counted where a case name is read. A clause-free `check n != 7 rejects Worse` drew a false `TRULIC2133`, and a record's or an alias's inline rejection `Lost` a false `TRULIC2003` whose help named the private owner, or, beside a `private error Lost`, called the inline name an error type. A bare `rejects Worse` that names a public alias's rejection drew a false `TRULIC2170`, a clause-free check that names it a false `TRULIC2176` naming the private declaration, `TRULIC2095`'s help listed private owners, and mutation analysis dropped the swap of a bare `reject Worse`. A private union or error `Fault` also took the name of a public checked alias `Fault`, so `rejects Fault.Worse` drew a false `TRULIC2171` or `TRULIC2176`. A public union's named construction (`Ev.Hit { A: 2, B: "x" }`) beside a private `Ev` drew a false `TRULIC2157`, or took the private union's payload order in the host. An imported private type now yields its name to a public declaration of any kind in another imported module, as type names do since #1459, and yields a case name to a declaration the module can name; alone, it still draws `TRULIC2176`, and no help names it. `PrivateNamesakeOwnerGridTests` crosses twelve namesake kinds with seven import shapes, the places a public error or a public checked alias is written, and both orders of the files.
- **BREAKING: The host's `JsonSerializer` reads a time value as `Parse` reads it (#1374).** `JsonSerializer` read an `Instant`, `LocalDateTime`, `Duration`, `Date` or `Time` with the host's own converter: in a field of a shape, an entity, an inline case or an error case, in a transition's `Command` record, in an alias whose base holds a time value, and as a generic declaration's type argument (`Pair<Instant>`, a generic union's case field of type `T`). So `"2026-01-01T00:00:00"` at an `Instant` took the machine's offset, a different instant on each machine, and `"PT2M"` at a `Duration` was refused. Each position now reads through the parser: an `Instant` needs an offset, a `LocalDateTime` refuses one, a `Duration` takes ISO 8601 and .NET text, and a `Date` or a `Time` takes what `Parse` takes (`"01/20/2026"`). In an inline case, an error case or a `Command`, a field changes only when it holds a time value its parser reads, through any alias, container or type argument, and that parser can be built; a generic union's case field of type `T` reads a time argument by the parser's rule and any other argument with the host's own options. Every other field (a `Map` of other values, a `Decimal`, a type whose parser cannot be built, `Pair<List<Instant>>`) keeps the host's form. An alias whose base holds a time value its parser reads (`type Stamp: Instant`, `List<Instant>`, `Map<String, Instant>`, `Pair<Instant>`) is read and written as its base value, the form `Parse` reads, not `{ "Value": … }`. Three limits (plan item CA, [#1513](https://github.com/trulic/trulic/issues/1513)): an alias over an `Option` (`type MaybeAt: Option<Instant>`), reached directly, through an alias, a container or a type argument, gets no converter for its time and keeps the form it had, since its parser takes only a host value (a converter a field had for a map or an exact number stays); a generic union's case field of `Option<T>`, `List<T>` or `Map<K, T>` is left as it was, and the host cannot read it (`JsonException`, `NotSupportedException`); and a field holding a generic record instantiated at a time type, where the record holds such an alias directly or through another record (`W: WithMaybe<Instant>` over `shape WithMaybe<T> { V: T, M: MaybeAt }`, `F: Two<Instant, Holder>` over `shape Holder { V: MaybeAt }`), gets a converter that writes that alias and cannot read it back, as it did at a number. A host type given as a type argument keeps the host's rule for the times it holds (`Pair<HostDto>`). Breaking, now a `JsonException` where the host accepted it: an `Instant` without an offset, with only a date (`"2026-01-20"`), or with a fraction finer than a tick (`.123456789`); a `LocalDateTime` with `Z` or an offset, with only a date, or with a fraction finer than a tick; a `Duration` as a bare day count (`"5"`, which the host read as five days); such an alias written as `{ "Value": … }`; and, where a map field now has a converter, the host's array of entries (`[{"Key": …, "Value": …}]`). Breaking, written differently: an `Instant` in UTC with `Z` (`"2026-01-01T08:00:00Z"`, where the host wrote `+00:00`, or kept the offset of a type argument or a command); a `LocalDateTime` whose host value has `DateTimeKind.Utc` or `Local` without its zone; a `Time` with a fraction without trailing zeros (`"09:30:00.1"`); an `Option` of a time as the time or `null`, where the host wrote `{"IsSome": …}`; a map with time keys or values in a field of a case, an error or a `Command` in the map form `Parse` reads; and a record held in a field that now has a converter (`P: Pair<Instant>`) with its declared field names, so the host's `PropertyNamingPolicy` no longer renames them. A field that carries an instant also keeps its tags (`@PII`) on its property, where the compiler dropped them. The options a type argument is read with are derived once for each options instance the serializer hands a converter, and frozen on .NET 8 and later; the original implementation compiled against System.Text.Json 7. #1513 raises the minimum to 9.0.4. §3.9.6.
- **BREAKING: A capability call in a `verify` row or an `example` value is `TRULIC2119` (#1374).** Over `contextual Sorted(xs: List<String>): List<String> using [Collation]`, the row `(["a", "B"]) == Sorted(["B", "a"])` on another function passed analysis, then stopped in the host (`TRULIC0001`, "There is no argument given that corresponds to the required parameter 'collation'"). A row holds no capability in any position, and an example is built where none is passed, so each such call is now refused at the call; the help points a call of the function under test to `it(…)`, which takes a capability past its parameters. A `forall` row stays outside the rule. §4.4.
- **An `emit` in a function compiles in every spelling (#1374).** `emit Seen(n)`, `emit Seen { N: n }` and `emit Ping` with the case bare, `emit Events.Seen(n)` through `type Events: Ev`, and `emit e` for a `let e = Ev.Seen(n)` passed analysis and stopped in the host (`TRULIC0001`: `__intents` does not exist, `Seen` does not exist, or "cannot convert from 'P.Ev' to 'Trulic.Runtime.IDomainIntent'"). A function now emits whenever its body holds an `emit`, a bare case takes the one visible union that declares it, and the event union is the union the value is typed by, under any alias. A transition whose `with` calls such a function is now `TRULIC2141`, as for a qualified `emit`. A caller of an imported function that emits only through its own calls now emits too, through a whole, a selective or an aliased import; its call stopped in the host (`TRULIC0001`, "cannot convert from 'DomainOutcome<long>' to 'long'"). §7.2, §7.4.
- **BREAKING: A value that is not an event is `TRULIC2189` in an `emit` and in an `emits` row (#1374).** `emit n` over an `Integer`, `emit S { N: n }` over a shape, `emit Card { Number: n }` (a type case's value written alone) and `emit Bad.Broke(n)` over an error passed analysis and stopped in the host. In an `emits` row, a literal, a string, an `if`, a `match`, an error's case and a positional case of a union no function emits (`emits [Audit.Logged(1)]`) passed on the event count, and a record (`emits [S { N: 1 }]`) and a named case of such a union stopped in the host (`TRULIC0001`). Each is now refused at the value, as is a type case's value written alone (`emits [1]` over `union Ev(Integer)`), which names the union to write it through (`Ev.Integer(…)`). A call of a function in an `emits` row leaves the row unverified. §7.2, §7.5.
- **§7.2, §7.3, §7.4 and §7.6 no longer show an `emits` clause on a function or a transition (#1374).** The grammar never had one, and such a clause is `TRULIC1001`. Emission is inferred: a function emits when its body holds an `emit` or when it calls a function that emits, and §7.4 now states that propagation instead of a checked signature. A transition does not emit, and a call in its `with` to a function that emits is `TRULIC2141`. §7.2 and §7.4 each carry a compiling example whose rows the docs gate runs.
- **BREAKING: An `emits` row compares a bare, an aliased or a positional event (#1374).** `emits [Seen { At: "2026-03-01T00:00:00Z" }]`, or the case named through an alias of its union, stopped in the host (`TRULIC0001`, "The type or namespace name 'Variants' could not be found"). `emits [Ev.Seen("…")]`, a positional payload, compiled with no check on the case or the payload, so a row that named another case passed; so did a bare fieldless case and a generic union's event. Every expected case of a union with a type case stopped in the host (CS8121), because the manifest tested the case's record where the event list holds the union that wraps it, and a type case (`emits [Ev.Integer(1)]`) named a record that does not exist. A type case is now compared as the value it holds. The manifest now names each event's case from the typed table and compares a positional payload as its field. A call of a function named like a case (`emits [Seen(1)]`, which was read as the case) leaves the row unverified, and the reason says so; a value that is no event is `TRULIC2189` (above). A row that passed on the event count alone now fails, is unverified, or is `TRULIC2189`, and an unverified row fails the build under the default `verify.failOn`. §7.5.
- **BREAKING: Sibling aliases stop implicit landings and context-free joins (#1436, #1452).** Concrete rows that expect a typed sibling container now stop the build instead of reporting a false Pass. Typed sibling containers at fields, case payloads, call arguments, row inputs, `rejects`/`emits` payloads and function bodies are now refused during analysis. Alias constructors also refuse sibling arguments, such as `UserId(o)` for an `OrderId`. The rule applies recursively through List, Option, Map and Result; a user-declared generic such as `Box<T>` is judged by its own construction evidence, not structurally (#1493). Inference without a contextual target also refuses sibling results: branches, inferred literal elements and bindings, repeated generic evidence and fold results report TRULIC2093. A type that an unannotated `let` takes from a later read is no target either, so `let us = []; let x = if (c) { us } else { os };`, with `us` later read as `List<UserId>` and `os` a `List<OrderId>`, is now refused too, as is that join inside a `List.Repeat` item. Repeated generic evidence is refused wherever a later read re-types its construction: behind `add` or `set` on a receiver whose element that read types (an empty builder, or one with an open element such as `Map { "x": Map {} }`), such as `let ps = [].add(Pair { A: u, B: o })` read as `List<Pair<Integer>>`, and in a fold's accumulator, such as `[1].fold([], acc => x => acc.add(Pair { A: u, B: o }))`. A type that another field of a construction infers, or that a fold's seed infers for its step, is no target either: `Pair { A: Pair { A: 1, B: 1 }, B: Pair { A: u, B: o } }` is now refused in either field order, also through a positional variant such as `One.Has(…)`. A type written at an `add` or `set` call (an annotated `let`, a parameter or return slot, a fixed field) still types the added item whenever the receiver's type equals it, whatever the receiver. Without a written slot, only a declared receiver types the item: a parameter, an annotated `let`, a function's return (`F(x)` or `x.F()`) or a fixed field, also through `filter`, `drop`, `reduce`, `get`, an unannotated `let`, a `match` binder, a callback or a fold over one. Any other receiver is typed by its own items, so a sibling pair in an item that no written slot types is now refused: `let x = [Pair { A: 1, B: 1 }].filter(p => true).add(Pair { A: u, B: o })`, a `List.Repeat`, `if` join or `map` result receiver, `[1].fold([Pair { A: 1, B: 1 }], acc => x => acc.add(Pair { A: u, B: o }))`, a field of an unannotated construction, a `match` binder over a map literal, and `[[1]].add([1].map(i => if (c) { o } else { u }))`. A fieldless case beside a refused pair, such as `One.Nada` in `Pair { A: One.Nada, B: One.Has(Pair { A: u, B: o }) }` or `[One.Nada, One.Has(Pair { A: u, B: o })]`, adds no TRULIC2157 of its own. For example, an untyped `let v = if (p) { ba } else { bb }` no longer chooses their shared shape `B`. Widen each source with a base-annotated `let` before a merge; scalars can also use `.Value`. Contextual results land separately, so a union listing both aliases still accepts them. Over `union Id(UserId, OrderId, B)` with `UserId` and `OrderId` aliases of the shape `B`, a `.map` callback's alias appended to a `List<List<Id>>` now lands in its own case; before, it took the `B` case, so a `match` on it chose the wrong arm. Aliases over different bases keep their ordinary diagnostics and numeric widening. A join with a raw or base value still widens to the base, and a later alias landing runs its checks. Each refused pair has one diagnostic owner (§3.3.1). Sibling-alias container comparisons keep only TRULIC2093 (#1437); ordinary alias/base equality keeps TRULIC2094.
- **The compiler reported `TRULIC2052` at a type case with an unsupported generic parser argument (#1374).** #1520 admits the enclosing union's own type parameter. `union Loaded<T>(Pair<T>, Card)` over `shape Pair<T>`, and `union Box<T>(Wrap<T>) { Nothing }`, passed analysis with no use at all and then stopped in the host (`TRULIC0001`, "#error: 'Trulic: cannot generate a parser for generic field type 'Pair' with an unsupported type argument'"). So did a case whose type argument is a container, such as `Pair<List<T>>` or `Pair<List<Integer>>`, and a container of such a type, such as `List<Pair<T>>`. That change gave the case `TRULIC2052` and named the case, the union and the argument. For a case, a field and an alias base alike, the message names the innermost argument with no parser and its kind, a type parameter, a container, a trait, an error, or a built-in type the parser does not read; before, `Pair<Pair<T>>` named `Pair<T>` and a trait argument was called "a container or type parameter". Nothing that built before is refused: a case `Pair<Integer>`, an alias over it and `List<T>` still build and parse (`GenericTypeCaseBoundaryGridTests`). The rule now reads the generated parser's own list of scalars, so a field or a case `Pair<Duration>` or `Pair<Rational>` builds and parses; before, a field of that type was `TRULIC2052`, which called `Duration` a container or type parameter. §3.5.3.
- **A module-qualified case names its module's union beside a local namesake (#1374).** With `import Review.Lib as L { Get }` and a local `union Status`, `Get(L.Status.Full(n))` was `TRULIC2099`, a match arm `L.Status.Full(v)` typed `v` by the local payload, and `check Make(s) != L.Status.Empty` beside a local `type Status` failed in the host. A case built through the library's alias stopped in the host too: `L.LStatus.Full(s)` and `L.LStatus.Full { N: s }` with no namesake, and the bare `LStatus.Full(s)` when only the alias is imported. Each now builds, matches and compares the union the qualifier's module declares, as §"Qualified names" says (`QualifiedCaseNamesakeGridTests`). Bare arms `Full(v) =>` over a value of the imported union read its payload beside a local `union Status`, also where the union's module is reached only through another module's function; before, `v` took the local payload (`TRULIC2115`). A `table` column of an imported union with bare row patterns failed in the host where an import list leaves the union out, and now runs. A pattern whose owner names nothing no longer reads a local case's payload. Beside such a namesake, `TRULIC2077` names the matched union by module (`Match on 'Gq.Lib.Status' does not cover variant 'Empty'`). A case written with a `Variants` holder through a visible owner, the union or an alias over it (`Status.Variants.Full(s)`, `LStatus.Variants.Empty`, `L.LStatus.Variants.Full(s)`), failed in the host and now builds the case; a comparison against such a value through an alias (`Make(s) == LStatus.Variants.Empty`) was `TRULIC2094` and now builds as its two-part twin does. A module-qualified arm over an instance of a generic library union (`L.Box.Held(v) =>` or `L.Box.Held { V: v } =>` over a `Box<String>`) failed in the host with or without a local `Box` (`CS0246` on the open `T`); it now binds `v` at the subject's type argument, as the bare arm does. A case value whose qualifier names nothing (`Q.Status.Full(1)` beside a local `union Status`) is `TRULIC2002` alone; the local `Status` no longer adds a `TRULIC2099`.
- **BREAKING: A row judges each value it writes at a typed slot by the rules its inputs follow (#1374).** Over `pure Hold(t: Instant): Instant`, the row `("2026-01-01T00:00:00Z") == Hold("2026-01-20T12:00:00")` built and read a time the text does not state; it is now `TRULIC2105`, as the same text in the inputs is. Every scalar text rule now judges every value on a row's expected side: a call's argument, an `is { … }` field or predicate, a `rejects` payload, an `emits` event, and a lambda inside any of them. So `LocalDateTime` (`TRULIC2109`), `Duration` (`TRULIC2108`), `Uuid`, `Date` and `Time` (`TRULIC2114`) texts are refused there too. Over `pure Wall(t: LocalDateTime): LocalDateTime`, which returns `t`, the row `("2026-01-01T09:30:00") == Wall("2026-01-01T09:30:00Z")` could pass on a UTC machine and fail at +01:00, because the host read the zone with the machine's; it is now `TRULIC2109`. A `Collation` slot takes a literal locale text, or an `if` or `match` whose every result is one: `(xs, 5) == …`, `(xs, "e" + "n") == …` and `it(xs, l)` over a lambda's `l` passed analysis and stopped in the host (`TRULIC0001`); each is now `TRULIC2115`, as a `String` expression at a `Moment` slot is. A row that passed before and writes one of these values now stops the build. See [Available Capabilities](docs/language-reference.md#available-capabilities).
- **BREAKING: Alias comparisons name the actual container types (#1448).** Main already refused the other covered programs but could name the wrong cause, such as bare `List`. An alias over `Result` deeper than 32 links compared with its exact base compiled before and now gets TRULIC2094, as the same comparison already did for `List`, `Option` and `Map`. Element clashes now name the sibling aliases or the alias and raw element; outer refusals name the actual operand type. Help for containers, payloads and plain scalar comparisons describes every alias layer without suggesting an unusable source spelling.
- **BREAKING: A name whose generated member would hide a member of `object` is refused (#1374).** These forms are now refused: a case of a union or an error, a transition of a block that generates `Command`, an example, or an inline rejection named `GetType`, `MemberwiseClone` or `ReferenceEquals`, an example of a generic record named `Equals`, `GetHashCode` or `ToString`, and a creation transition without parameters (in a non-generic block without capabilities that generates no `Command`), or a function without parameters (and, if contextual, without capabilities), named `GetType`, `MemberwiseClone`, `ToString` or `GetHashCode`. A transition that takes its state or has parameters, in a block that generates no `Command`, and a function with parameters or capabilities overload `object`'s method instead and stay free. Each is `TRULIC2169`; an inline rejection is `TRULIC2003`. Each emits a nested record or a static member that hides the member `object` gives its class (CS0108, or CS0114 for a method that hides the virtual `ToString` or `GetHashCode`), which changes what `x.GetType()` or `x.ToString()` binds to in host code that uses the generated type. `trulic compile` built these modules before, since it does not stop on that warning; a host that treats warnings as errors failed on them. Rename the case, transition, function, example or rejection, for example `GetType` to `GetKind`. A union with type cases already refused these case names, under a false reason; the message now gives this one. A generated rejection union (`CreateRejection`, `<Function>Rejection`) whose owner is named `GetType`, `MemberwiseClone` or `ReferenceEquals` now names that owner's variant with a trailing `_` (`GetType_`), as it already did for an owner named like a record member. See [§2.3](docs/language-reference.md#23-names-and-identifiers).
- **A name that analysis accepted but the host refused is now refused at analysis (#1374).** Each of these passed analysis and then failed in the generated C# (`TRULIC0001`), so moving the error to analysis breaks no build that worked:
  - `Clone` as a field, a case's payload field, a transition parameter, a non-generic record's example (`TRULIC2169`), or an inline rejection of an alias or a non-generic record (`TRULIC2003`). C# does not allow a member of that name in a record.
  - A case of a union or an error, or a transition of a block that generates `Command`, named like a member its own record declares: `Equals`, `GetHashCode`, `ToString`, `PrintMembers`, `EqualityContract`, and `Deconstruct` with a payload (`TRULIC2169`). Also `Clone` where the case sits in a record, and `Parse`, `ParseDraft` or `ParseAt` for a case without a payload of a union of inline cases.
  - A case declared twice in one union or error (`TRULIC2003` at the second, naming the line of the first).
  - A transition whose name collides with the `Apply` or `Replay` that a block's facts emit, in a block whose overloaded transitions turn its commands off (`TRULIC2104`). The member list that `TRULIC2104` reads now comes from the emitter, so a transition is refused for exactly the names its block emits.

  A transition of a generic block, or of a block whose transitions overload a name and that has no facts, may now be named `Command`, `Apply` or `Replay`; that block generates none of them, and `TRULIC2104` refused the name before. A transition of a whole-record block may be named `IsTerminal`, and one of a block with no facts, no seed and no creation transition may be named `Replay`; neither block emits that member. An inline case with a payload of a union with type cases may be named `Parse`, `ParseDraft`, `ParseAt` or `TryGet`: its factory overloads the struct's method, as a plain union's case does. The message for a field named `GetType`, `MemberwiseClone` or `ReferenceEquals` now gives the true reason: the field's positional parameter binds to the member `object` gives, which C# refuses. See [§2.3](docs/language-reference.md#23-names-and-identifiers).
- **A union may take the name of a payload field of its own case (#1374).** `union K { Other(K: Integer)  Nothing }` passed analysis and failed in the host (`TRULIC0001`, CS1061): the boundary parser read the field into a local `K`, which hid the union in `K.Other(K)`. The parser now reaches the union from `global::`, so the module compiles and runs, for a union of inline cases, a union with type cases and a state of a `transitions` block, as an `error` of the same shape already did. For the same reason a union may now be named `GetType`, `MemberwiseClone`, `ReferenceEquals` or `Finalize`; `TRULIC2169` refused those names only because the parser's spelling of the union met the member `object` gives.
- **An inline rejection or an inline case may take a name that no generated member holds (#1374).** `shape Box { K: Integer  check K > 0 rejects CompareTo }` and the same check on an entity were `TRULIC2003`, but the record implements `CompareTo` explicitly, so the name collides with nothing. `rejects Deconstruct` on a generic shape or entity was `TRULIC2003` too, but the rejection's record has no positional parameters, so it has no `Deconstruct`. An inline case `CompareTo` of a union with type cases was `TRULIC2169` for the same reason. Each now compiles and runs. An inline rejection is still refused for a name that a class which holds it declares. §2.3 now names `Checked`, not `Validate`, as the alias member that is held without a `check`.
- **BREAKING: Alias comparisons keep their nominal boundaries through transitive imports (#1425).** Sibling aliases that reach a module only through an imported field now report `TRULIC2093` in comparisons, list and `Some` builders, and verification rows. An imported alias compared with a raw value, such as `r.F == true`, now reports `TRULIC2094`; unwrap the alias explicitly. These programs compiled before despite the rule in [§3.3.1](docs/language-reference.md#331-coercion-lattice-nominal-isolation). A call argument of a sibling alias was already refused; it now reports `TRULIC2093` instead of `TRULIC2147`, and names a foreign alias with its module (`C.OrderId`).
- **BREAKING: A stored container lands at an alias over its container, and owes the alias's checks (#1374).** With `m: Map<String, B>` and `type Prices: Map<String, BA> check value.Length > 1 rejects E.Bad`, `pure G(m: Map<String, B>): Prices { return m; }` built clean and then threw `not a valid Prices` at run time for a one-entry map. Now it is `TRULIC3020` at `m`, with the remedies a landing of a `Map<String, BA>` gets: a guard, the function's own `check`, `match Prices(m)`, or `rejects E.Bad` with its row. A guard and an own `check` discharge it only where Z3 reads the alias's check; `value != None` on an `Option` is not read yet, so there only the clause and `match` work. A value Z3 does not read, such as a `fold` result or a `let` bound to a list literal, is refused rather than failed, and the same two remedies apply. The rule holds for a `List`, an `Option` and a map's keys, at a `return`, an argument, a record field, an annotated `let`, a `with`, a `match` or `table` result, an argument in the function's own `check`, inside `Some(…)` and a list literal, a transition's payload and an arrow's `with`, at an alias over `Prices`, and when an element is itself an alias over a container, which is refused as an element landing. A transition target that writes the variant bare, `Empty => Full(m)`, now converts `m` at the payload's type as `State.Full(m)` does; before, it stopped in the host (`TRULIC0001`). The seed of a `fold` that does not take the slot (`ms.fold(m, …)`, `ms.fold(if (f) { m } else { n }, …)`, `ms.fold(Some(m), …)`) is no landing, and no part of it is, since the fold accumulates at the seed's type and only its result lands; before, the seed or a part of it got a false `TRULIC3020`, and `xs.fold(Some(0), …)` at `Option<Pos>` a false `TRULIC2173` at the `0`. Such an `Option` result now lands at the alias element by element, which the encoder refuses (`TRULIC3020`) whatever the clause carries: there only `match` or constructing each element explicitly works. A `map` callback whose result does not fill the list's element, a stored result or one wrapped in `Some(…)` or a list literal (`ms.map(x => Some(if (f) { x } else { x }))`, also over a `List<List<BA>>`), is no landing, and no part of its result is, however it branches: the list the call returns lands element by element, where the emitter converts it. Breaking: a module that built clean with such a landing fails until it takes a remedy, and a clause that carries the rejection now owes its row (`TRULIC3002`) where it was dead (`TRULIC3003`). §3.3, `StoredContainerAliasLandingGridTests`.
- **A bare variant takes the payload of the union it names (#1374).** Beside `union Other { Full(D: Decimal) None2 }` declared first, the verify row `Fill(Empty, 1) is Full(1)` of `union Box<T> { … Full(V: T) … }` wrote `1` at `Other`'s `Decimal` and stopped in the host (`TRULIC0001`), and so did `Box.Full(1)` and a bare transition target `Full(v)` of a generic union, whose `Box<T>.Full` missed the registry. The emitter now reads the variant through the union the typing pass binds, then the spelling without its type arguments, and a bare name only where one visible union declares it.

- **A check can reject with another alias's or record's rejection.** Beside `type Code: Integer check value > 0 rejects Low`, a shape's, an entity's or an alias's `check N > 0 rejects Code.Low` passed analysis, then stopped in the host over the generated `Create` (`TRULIC0001`, "cannot convert from 'Code.Rejection' to 'Code'"). It now compiles, and `Create` returns `Code.Low`, alone or in the `CreateRejection` union beside the type's own rejections. A `match Other(i) { Code.Low => … }` over such an alias is the handling form, as it is for a declared error's member; before, the match read the alias value and the host refused its arms. The arm may name the kind through any import of the alias's module: under `import Fro.Lib as L { Other }`, `L.Code.Low => …` now compiles, for a declared error's member too, where it was `TRULIC2157` ("`Code.Variants.Low` names nothing here"). The owner may also come from a module the consumer does not import: where `Fro.Lib` imports `Fro.Base { Code }` for `Other`'s check, `match Other(i) { Low => …  Big => … }` under `import Fro.Lib { Other }` now compiles, where it was `TRULIC2157`. Only an arm the compiler re-rooted on the owner is read against that owner where it is declared. An arm qualified by another declaration than the owner, such as a local `Code` where the check names the library's `Code`, or by an alias over a subject of another union, is `TRULIC2098` naming both, where it was `TRULIC2100` "names a type with no variants": an alias's own rejections are its variants. A kind the alias does not reject (`Code.High`) is `TRULIC2100`, which calls the alias the type the pattern names. A function's check already compiled, and a transition still takes only a declared error (`TRULIC2103`). §3.3, §4.7.6 (`ForeignRejectionOwnerGridTests`).
- **BREAKING: A dead member of an imported error fails the build (#1374).** Over `error E { Low, Dead }` in another module, a function whose body never produces `Dead` (or produces it only behind a guard no input meets) now gets a `Failed` rejection-completeness result, as for a local error (ADR-0010). `rejects E` over an imported error was the warning `TRULIC3003`; `rejects L.E` is new and fails the same way. The result points at the clause. A member the function only hands on from a callee needs a `rejects` row that witnesses it, as for a local error. A row that passes witnesses the member it names by the module that declares it (`RejectionCompletenessOwnerTests`).
- **A `rejects` clause names its owner behind a module qualifier, as a check does (#1374).** Under `import P.Lib as L`, `rejects L.E.Low` beside `check n > 0 rejects L.E.Low` was `TRULIC2171` ("'L.E' is not an error type"), though `L.E` is one. The clause now resolves `L.E.Low`, `Lib.E.Low`, `P.Lib.E.Low`, the module's own `P.An.E.Low`, the whole `L.E`, and an alias's or a record's rejection (`L.Code.Small`) to the declaration the qualifier binds, so `rejects E.Low` and `rejects L.E.Low` are one channel. An owner the import list leaves out is `TRULIC2001` at the clause (`'L' does not bring 'E' into scope`), as it is at a check's head, and is never read as a same-named local type. `RejectsClauseQualifiedOwnerE2ETests` runs each spelling. "Qualified names", §4.2.
- **A stored `Map` of an alias fills a `Map` of its base, and the reverse.** With `type BA: B`, a `Map<String, BA>` returned as, passed to, stored in or bound to a `Map<String, B>` passed analysis and then failed in the host (`CS1503`); the compiler now converts it entry by entry, as it does a `List<BA>` or an `Option<BA>`. The same holds for an alias as the key (`Map<BA, Integer>`, `type K: String` in `Map<K, Integer>`), for a map inside a `List` or an `Option` or holding one, for an alias over the map (`type Prices: Map<String, BA>`), for a verify row's input and its expected value, and for a `Map<String, Bill>` at a `Map<String, Totalled>` slot of a trait `Bill` declares. A stored map of an alias beside one of its base in an `if`, `match` or `table` that no slot types now joins at the base map; before, it was `TRULIC2115`. An untyped map literal of a shape beside a stored map of a trait the shape declares, in a `match` or inside `Some(…)`, failed in the host; it is now `TRULIC2147`. A stored map of the shape beside one of its trait moves from `TRULIC2115` to `TRULIC2147`, and a `TRULIC2115` between two maps names the key or value where they part (§3.6, §3.8).
- **A bare `it` compiles as a `match` arm body in a row.** Over `pure Seed(): Integer`, the row `() == match true { true => it, false => 0 }` was refused with `TRULIC2050`, which said the arm's body is a statement; `it()` in the same arm compiled. A bare `it` there now applies `Seed`, as it does in every other expression of a row, a nested arm and a `forall` row among them. Over a function that takes arguments, the arm is only `TRULIC2128`, and outside a row only `TRULIC2069`, with no `TRULIC2050` beside it. An `it` written as a match pattern in a row, `() == match 7 { it => 7 }`, stopped `trulic compile` with an internal error ("ExpressionEmitter reached a raw `it` subject keyword"), and `it()` there was `TRULIC2157` ("`it` names nothing here"). Each is now `TRULIC2158` at the `it`, as is `it` in a list pattern (`[it]`) and after a comparison operator (`> it`, which was `TRULIC1001`, "expected a value after the comparison operator"): a pattern compares with a constant, and `it` applies the function; compare in a guard, `v when v == it`. An arm the emitter drops as unreachable is not checked by the constant-pattern rule, as §3.15.12 says: a call, a list or a comparison with a parameter there (`_ => 0, Sink(3) => 1`), which was `TRULIC2158`, now compiles, and the emitter drops the arm. The proof tier now encodes only the arms the emitter keeps, so a `forall` claim over such a function, or a claim whose own `match` has such an arm, is proved or refuted on the live arms where it was `TRULIC3007`. An arm the emitter drops after a numeric cover, a Boolean pair or a redundant numeric arm, as `_ => 99` in `match n { >= 0 => 1, < 0 => 2, _ => 99 }`, is now only the warning `TRULIC2049`: it was also the error `TRULIC3022`, which failed the build, and `trulic compile fix` no longer removes it. The coverage report no longer counts a dropped arm's lines, as it already did not count a dropped table row's. The guard-cover proof reads only the kept arms too, so a total guarded match with a dropped duplicate case, `Hold(k) => 1  Hold(Sink(3)) => 99  Free when true => 2`, is only `TRULIC2086`; it was also `TRULIC2097` and the locked `TRULIC2077`. §6.1.2.
- **An arm or a table row the emitter drops adds no complexity, no coverage and, but for an extern call, no proof refusal.** Over `b: Boolean`, `match b { true => 7, false => 8, _ => 99 }` had cyclomatic complexity 3 in the `TRULIC3023` ceiling, the docs `cc`, the evidence `cc` and the Cobertura `complexity`. It is now 2, the two arms that run, and an arm after a numeric cover (`>= 0`, `< 0`, `_`) is the same. So an owner's `cc` can go down, and an owner over the configured `max` can pass. A guard the proof tier cannot state in a dropped arm, as `5 when Some(n) > None => 3` after `_`, refused the whole function: a `forall` claim was sampled (`TRULIC3006`), a `TRULIC3022` on a live arm was lost, and `TRULIC3005` named no row. Such a claim now goes to Z3 as the function without the dropped arm does. It can be proved, or it can be `TRULIC3007` where the live arms hold a form the encoder does not state, which fails the build. A dropped table row is read the same way: over a `table` whose row `(5) => if (Some(n) > None) { 3 } else { 4 }` follows `(_) => 2`, a `forall` claim was the warning `TRULIC3008`, which the default failing set excludes, and is now the error `TRULIC3007`, as it is without that row, since the encoder does not state a `table`. Extern taint still reads every written arm: a call to an `extern` in a dropped arm still makes a `forall` claim `TRULIC3013`, with a reason naming the call, and the docs still publish `reachesExtern`. A dropped arm that does not return no longer decides whether its `match` exits. So it no longer makes coverage credit a sampled claim with a line after the `match` that no sample runs. In an `if` chain whose inner `match b { true => return 2, false => return 3, _ => { let unused = 9; } }` is followed by `return 99`, `TRULIC3022` said to make the inner `if` unconditional and coverage counted `return 99` as an uncovered line. Now `TRULIC3022` names `return 99` as the code after the chain that no input reaches, and coverage counts it dead, as without the arm. Mutation testing no longer runs a variant after an `if` whose then side ends in such a `match`, as `return n - 1` after `if (n > 0) { match b { … } }`, when no row takes the false side that alone reaches it. The refusal check also reads a kept arm whose body is an expression or any statement (`if`, `let`, `reject`, `emit`): `_ => if (Some(n) > None) { 2 } else { 2 }` was `TRULIC3007` and is now refused before Z3 (`TRULIC3008` when the sampler cannot run it either), as the same ordering in a guard is. An `extern` call in an arm whose body is an `if`, `let`, `reject` or `emit` statement, kept or dropped, as `_ => if (n < 0) { return 1; } else { return Hash(n); }`, was refused with a reason naming the function, as reaching the extern "through a check clause"; it is now `TRULIC3013` with a reason naming the call ("call to `Hash`"). Coverage now asks the emitter's one rule whether a then block exits, as the if chain's lift does: a then block that exits through a statement `match` before a statement that never runs, as `match b { true => return 2, false => return 3 }; let unused = 1;`, exits. So a sampled claim whose samples take that `if` is no longer credited with the code after it. §6.6.2, §3.15.12.
- **TRULIC3022 locates dead continuations of `if` chains (#1361, #1417).** Before, an exhaustive chain could name its live last `if`; now it names the dead continuation or redundant terminal condition. Both spellings carry dead continuations through enclosing branches whose siblings exit, with matching coverage evidence. A terminal condition that can fail reports its unreachable false outcome without an editor fade; its evaluation must remain. §6.6.3.
- **BREAKING: A capability on a `pure` function, or a capability named twice, is `TRULIC2008`.** `pure PU(n: Integer): Integer using [Moment]` passed analysis, and each row that passed the capability (`(1, "2026-03-01T00:00:00Z") == 1`, `(1) == it(1, Hold(…))`) or a body that read `Moment` stopped in the host (`TRULIC0001`), because only a contextual function gets capability parameters. `using [Moment, Moment]` and `using [Moment, CauseId, Moment]` stopped in the host on every row ("The parameter name 'moment' is a duplicate"), on a function and on a `transitions` block alike. A `transitions` block's unknown capability (`using [Seed]`) is now refused as a function's is. An unknown capability is reported once per name, however often the clause repeats it, and its help lists the declared capabilities. On a function, each TRULIC2008 now stands at the `using` clause (the unknown-capability error stood at the function name), and the two new ones name the remedy. A `transitions` block's error stands at the block that writes the capability: a union's unknown capability is not reported again on a shape's or an entity's block that decorates the union. An empty `using []` stays legal on any kind. Breaking: two forms used to build and are now refused. A `pure` function with a capability that no row passed and no body read: declare it `contextual` or delete the clause. A decorating block that repeats a capability, `transitions on St { using [Moment, Moment] … }`, which decoration merged silently: name it once. § Available Capabilities.
- **BREAKING: A positional pattern on a type case is refused (#1374).** Over `union Hold(Box, Other)`, `match hd { Box(Inner { A: 1 }) => 1  _ => 0 }` passed analysis, and the generated code dropped the payload, so the arm matched every `Box`. `Box(i)`, `Hold.Box(i)`, `Box(i, j)`, `Box b(i)` and, over a generic case, `Pair<Integer> p(i)` gave a false error or none. Each is now `TRULIC2096` at the pattern, at the top of an arm, in a case's payload, a record field, `Some(…)` and a table cell, also in an arm or a row an earlier one makes unreachable, and its message names `Box b`, `Box { … }` and `Box b when …`. Analysis reads `Box(i)` as `Box i`, so the arm's body is checked as that; a name it leaves unread, such as `j` in `Box(i, j)`, adds no error of its own. `Hold.Box { In.A: 1 }` and `Hold.Box b { … }` now match the case through `Box`'s fields, as `Box { … }` does; before, each was `TRULIC2070` with an empty field list. Over `type BoxA: Box` and `union Hold(BoxA, Other)`, a record pattern on the case reads the record the alias holds, bare or qualified: `BoxA { In.A: 1 }`, `BoxA { In: i }` and `BoxA { In: { A: 1 } }` stopped in the host (`TRULIC0001`, "'BoxA' does not contain a definition for 'In'"), and `Hold.BoxA { … }` was `TRULIC2070`; both now match and run. Over `union Hold(Box, Pair<Integer>)`, `Pair<Integer> { V: 4 }`, `Pair<Integer> p { V: 4 }` and `Hold.Pair<Integer> { V: 4 }`, also through an imported union's module (`Lib.Hold.Pair<Integer> { V: 4 }`), now match the case through `Pair`'s fields, and in a `match` arm or a table row a name they bind is typed at the case's instantiation (`Pair<Integer> { V: v }` binds an `Integer`, `Pair<String> { V: s }` a `String`; a transition source, a fact head and an alias of a generic case do not yet read it so); before, each was `TRULIC2100` "Pattern 'Pair' is not a variant of 'Hold'". A construction `Hold.Box { In: i }` stays `TRULIC2070`, now with a message that says to build the `Box` and write it alone or as `Hold.Box(value)`. A project with a positional pattern on a type case built before and now stops. §3.5.3.
- **TRULIC2147 names each type argument's module when two record heads spell alike (#1374).** With `Wrap` in one module and an `Inner` in each of two others, the message said that `Wrap<Inner>` is not `Wrap<Inner>`. It now says `P.Core.Wrap<P.Host.Inner>` and `P.Core.Wrap<P.Lib.Inner>`.
- **A transition that rejects with a field's value takes its error from the value.** Beside `error Kind { Bad }` and a field `Kind: Holder`, where `shape Holder { Bad: Fault }`, `otherwise rejects Kind.Bad` rejects with the `Fault` the field holds, and a row names that member (`rejects Fault.Worse`). Such a module passed analysis and failed in the host ("cannot convert 'Fault' to 'NoRejection'"). Beside a `check` that rejects with `Fault`, in a block or in a decorating block's clause, it drew a false `TRULIC2056`, and a private `error Kind` drew a false `TRULIC2177`. The value's type is followed through aliases (`type Alias: Fault`), and the generated code spells the error from its module, so it needs no import of it. A row that names the error (`rejects Fault.Worse`) still needs it in scope, and its refusal now spells the block's error from its module (`'Box' transitions rejects 'P.L.Fault'`) and names the import (`import P.L { Fault }`); a row may instead write the member alone (`rejects Worse`). The remedy for a check the arrow owes names the error the same way. Where a type the module declares or imports holds the error's name, the help and the remedy say to rename that type or leave it out of its import before importing the error, since the import collides with it, and the remedy offers the field's value the block reads (`check n != 7 rejects Kind.Bad`), which names no type. A union's block that rejects with a value lends that error to the shape that decorates it. The docs and the hover show the error beside the spelling (`Kind.Bad: Fault`; doc artifact 0.40). A head that names a field is the field whatever else is named like it, so these forms are now legal when the value's type is a declared error: a field head with no type of its name (was `TRULIC2001`), a field head beside a `shape` or `enum` of its name (was `TRULIC2103`), a deeper path (`Kind.Inner.Bad`, was `TRULIC2001` twice), a parameter's member (`rejects k.Bad`, a host failure), a field itself (`rejects Err` over `Err: Fault`, was `TRULIC2095`) and a parameter itself (`rejects why`, was `TRULIC2095`). These forms hold in a command's `check` and `otherwise`, and in a fact's `check` (see the next entry). A decorating shape owes no import for the error a union's value rejection lends, but a type of that name declared or imported in its module is `TRULIC2001` at the block, as for a lent owner. A qualified owner nothing declares is now `TRULIC2001` once, not twice. **Breaking:** in a transition, a value whose type is no declared error, such as an `Integer`, a union or an intrinsic call's result, is now `TRULIC2103`, not `TRULIC2123`, and a value of the built-in `ExternFault` is `TRULIC2059`, not `TRULIC2123`. In a record's check, a field head with no member is `TRULIC2123`, not `TRULIC2001`. A module that built before still builds; only a suppression or a test keyed on the old code changes. Reject with a member of a declared error, or rename the field. ("Qualified names", `TransitionFieldValueGridTests`)
- **A fact that rejects with a field's value takes its error from the value.** Beside `error Kind { Bad }` and a field `Kind: Holder`, where `shape Holder { Bad: Fault }`, a fact's `check N < 1 rejects Kind.Bad` rejects with the `Fault` the field holds, and its group's `Apply` and `Replay` return that error. Such a module passed analysis and failed in the host ("cannot convert from 'Fault' to 'Kind'"). A fact's check now reads its head as a command's does: the field head with no type of its name (was `TRULIC2001`), beside a `shape` or `enum` of its name (was `TRULIC2004`), a deeper path (`Kind.Inner.Bad`), a member of the fact's binding (`rejects e.Bad` under `Hit e`, was `TRULIC2001`), a field itself (`rejects Err` over `Err: Fault`, was `TRULIC2095`) and a payload field the head binds (`rejects w` under `Hit(w)`) are legal when the value's type is a declared error. The group's error is the one its first check rejects with, read from the value's type through aliases and with its module, so the generated code needs no import of it; a row that names it does, and its refusal names the import, as for a command's row. A row of facts names a member of that error, written qualified, bare or with a payload, and its payload is judged at that member's fields: a row typed at the spelled `Kind` drew a false `TRULIC2115`, and a row over a field itself was not judged at all, so an invalid payload passed analysis and broke the generated code. A private `error Kind` the spelling names no longer draws a false `TRULIC2177`; a private `Fault` the value has does. A value of another error than the group's is `TRULIC3004`, and a check that reads a value leaves no member of its error dead (`TRULIC3003`). The docs show the group's error as the module spells it, qualified by its module where the module does not reach it by its name, which a static check's group now shows too (`P.L.Fault`, where it showed `Fault`), and a fact's value check beside its error (`Kind.Bad: Fault`; doc artifact 0.41). **Breaking:** in a fact's check, a value whose type is no declared error is now `TRULIC2103`, and a value of `ExternFault` `TRULIC2059`, where the head's spelling drew `TRULIC2001`, `TRULIC2004`, `TRULIC2095` or `TRULIC3004`, or passed analysis. The parser no longer records a group's error (`HandlesGroup.Rejects` is gone from the syntax tree); analysis answers it. ("Qualified names", §3.6.1 Facts, `FactCheckRejectionHeadGridTests`)
- **The reference index reads a type's name in the module that writes it.** Where two modules each declare a type of one name, `docs.json`'s `referenceIndex` read every reference to that name as the module listed last, so the order of the files added a false reference and dropped the true one. Each name now resolves where it is written: through the module's own declarations and imports, a type case a fact's head or an arrow's source names in its union's module, and a group of facts' error by its declaring module. A function's rejection channel resolves through the owner it names, an error or an alias's or a record's rejections, so a channel behind a module qualifier or written as a member (`rejects L.E`, `rejects P.Lib.E.Low`, `rejects E.Low`) now has its edge, which it never had, and a channel that names an alias's rejection (`rejects Neg`, `rejects Amount.Neg`) references that alias. (`ReferenceIndexScopeTests`, `FactCheckRejectionHeadGridTests.TheReferenceIndex_NamesTheGroupsErrorByItsModule`)
- **BREAKING: A payload is judged against the case the binder resolved, by its declaring module (#1374).** A bare case two unions declare (`Held { H.A: 1 }` at an `S` slot, with `S.Held` and `T.Held`) had no case for the payload rules, so a path, an unknown field or a missing field reached the host (`TRULIC0001`). A qualified case took the first module's case of that name by import order: with `Probe.Left.Status.Held(H)` and `Probe.Right.Status.Held(N)`, a valid `Right.Status.Held { N: 1 }` was refused (`TRULIC2070`) when `Left` was imported first. A valid bare `Held { N: 1 }` at an alias of `Right.Status`, a qualified case whose name another visible union shares, a qualified case of a generic union an import list hides (`Right.Box.Full { N: 1 }`), and `Status.Held(x)` at an alias of a hidden `Status` were emitted under the wrong name or without the instance. `trulic compile fix` wrote another union's field names into a positional case: a local namesake's into `Right.Status.Pair(1, 2)` and into a bare `Pair(1, 2)` at an imported union's slot. It now leaves both. A bare `Pair(1, 2)` at an alias of a union no import names was a false `TRULIC2002` ("Function 'Pair' is not defined"). Now the payload rules, the path rule and the emitter's construction read the case from the typed table; the other readers that still read a case by its name, and why each stays, are listed on `VariantConstructionAnalyzer.PayloadCases`. A payload builds its case, so a path there is one `TRULIC2010` at the path, as in a shape's construction; its head counts as written, and its value is typed at the field it ends at. Breaking:
  - a positional case of two or more fields that analysis passed before is now `TRULIC2067`, because its case is the slot's: `Rect(n, n)` at a `Shape` slot beside `shape Rect`, and a bare `Pair(1, 2)` beside a second visible `Pair`. The message no longer quotes a head to paste. It names the case and its fields in prose, "Variant 'Shape.Rect' has 2 payload fields; write it by name, with its fields W, H", in a construction and a verify row's `rejects` head alike;
  - `trulic compile fix` rewrites a positional case only where the rewrite is sure to build the same case: a bare call or bare positional pattern of a case its own module declares, whose owner has no type parameters, with no type of that name in scope (a shape, an entity, an alias or a union), and no other visible union or error declaring the case. It writes the bare record literal with the case's fields, `Pair { X: 1, Y: 2 }` for a call and `Pair { X: a, Y: b }` for a pattern. That literal builds the case at every slot, an arrow's target among them, beside a shape of the case's name in a module the consumer does not import or whose import list leaves it out; before, an arrow target built that shape, and the host refused it (`TRULIC0001`). It leaves every other positional case to its author, where before it rewrote it: a call under its owner (`Room.Checking(rid, n)`, `OrderError.InvalidPayment(1, 2)`, `Box<Integer>.Pair(1, 2)`), a case another module declares, and a bare call or pattern of a generic union's case, since the call and the brace infer its parameters differently (`Pair(1, 2)` of `Box<T> { Pair(X: Integer, Y: Integer) Full(V: T) }` is `TRULIC2157` as a brace);
  - a `check` in a function with no `rejects` clause names the one visible union or error that declares its head, in every form (`Zero`, `Bad(1)`, `Bad { N: 1 }`), and the emitter builds it from that case; two declarers are `TRULIC2133` (before, the emitter built one of them), and a declarer only an import list hides, or none, is `TRULIC2001`. A qualified head there names its written owner, which its qualifier must bring in (`TRULIC2001`). §4.2, §5.6 (`PayloadCaseGridTests`).
- **A name that collides with a member the compiler generates is refused at analysis, not in the host.** `type Rejection: Integer check value > 0 rejects Low` passed analysis and failed in the host (`TRULIC0001`): the record struct would declare its own nested `Rejection`. It is now `TRULIC2169`, and so are `Variants` beside an inline rejection and `CreateRejection` beside checks of more than one owner, for an alias, a shape or an entity. Without that nested type, the name stays free. The same holds for the members a declaration names inside its own class. A field named like a nested type is `TRULIC2169`; the fields `Rejection` and `Variants` were `TRULIC2003` before. An example named like its record, a field, a member the record declares, a nested type or the `Command` its `transitions` block generates is `TRULIC2169` at the example, and a second example of one name is `TRULIC2003`; a generic record's examples refuse only its name and the nested types, and a generic record's field may take a nested type's name. **Breaking:** `example Create` on a shape or an entity without a check compiled before and is now `TRULIC2169`, because `Create` is held for a record whether or not it has a check, as it is for a field `Create`. Rename the example. An inline rejection named `Message`, or, in an alias, `EqualityContract`, `PrintMembers` or `CreateRejection` beside a second owner, is `TRULIC2003`, and one named like its own owner is that error alone. A generic record's inline rejection may now take the name of a field or of a member only the generic type holds, such as `Parse` or `Create` (`rejects Parse` in `shape Box<T>`), since the rejection sits on the companion class, and one named `Command` is refused only beside a block that generates the `Command` union; both were a false `TRULIC2003`. Each of the others failed in the host. Some names now compile: an alias, a shape or an entity named `GetType`, `MemberwiseClone`, `ReferenceEquals` or `Finalize` with an inline rejection; an alias named `EqualityContract` with checks of two owners, whose variant record in `CreateRejection` is `EqualityContract_`, as `Value_` is; and an alias, a shape or an entity that names its own rejection both bare and as `Zed.Small` or `M.Zed.Small`, which counts one owner (§2.3, §3.3, §4.2, `GeneratedMemberNameGridTests`, `HostMemberNameTests`).
- **A subject application with the wrong number of arguments is refused in the row.** Over `pure Twice(n: Integer)`, `(3) == it(1, 2) - 0`, `(3) == it() - 0` and a bare `(3) == it - 0` passed analysis, then stopped in the host over the generated manifest (`TRULIC0001`, "No overload for method 'Twice' takes 2 arguments"); in a `forall` row the proof tier refused it (`TRULIC3007`), but over a `contextual` function it only warned (`TRULIC3008`) and the build passed. Each is now `TRULIC2128` at the `it`, in an input, an expectation, a `match`, a lambda and a nested `it(…)`: `it(args)` takes the count a row's inputs take, one argument for each parameter and then up to one for each capability of a `contextual` function, and a bare `it` applies only a function that takes none; over `Twice` its message says to write `it(…)`. A project whose contextual `forall` row has a wrong count built before and now stops. §6.1.2.
- **A pattern that its position cannot hold is refused at the pattern (#1374).** A record destructure over a number, a text, an `Option` or a list (`match n { R { N: v } => v  _ => 0 }`), and a literal over a union, an enum, an error, an `Option` or a list (`match TwoColor(n) { 3 => 1  _ => 0 }`, `match HoldC(n).C { 3 => … }`), passed analysis and stopped in the host over generated code (`TRULIC0001`). It is the same at the top of an arm and in a record field, a case's payload, `Some(…)` and a table cell, over a parameter, a call, a call with several rejection owners and a `let` bound from one. Now the destructure is `TRULIC2147` and the literal is `TRULIC2101`, one error at the pattern. A project with a `0` arm over an enum built before, matching its first case, and now stops. Each message names the type of the position the pattern matches. Its help names no case: it says to match a case of that type, or to write `_`, which matches any value there and so broadens the arm. §3.15.12.
- **A path in a record pattern reads the field at its end (#1374).** `match b { Box { In.A: 1 } => 1  _ => 0 }` passed analysis, and the host refused the generated C#: "'Box' does not contain a definition for 'A'". It now reads `In.A`, as `Box { In: { A: 1 } }` does, also in a case's payload and a table cell, and a name at its end binds the type of the last field. Paths that share a head read one value, and a segment the record does not declare, or one after a union, is `TRULIC2123` at that segment. A repeated field is `TRULIC2036` with the path as written. Rename, go-to-definition and find-references follow each segment, in an arm, a table cell, a record field, `Some(…)`, a case's payload and a handling kind, positional or named; renaming a handling kind's error field reaches a named kind too. §4.7.6.
- **A subject application past a row's leading inputs takes a contextual function's capabilities as those inputs do.** Over `contextual Stamp(label: String): Instant using [Moment]`, `("x") == it("y")`, `("x") == it("y", "2026-03-01T00:00:00Z")` and, over `contextual Now(): Instant using [Moment]`, a bare `it` passed analysis, then stopped in the host over the generated manifest (`TRULIC0001`, "no argument given that corresponds to the required parameter 'moment'", "cannot convert from 'string' to 'System.DateTimeOffset'"). A capability that `it(…)` leaves out now takes the canonical default the run supplies, as a leading input left out does, and not the value the leading inputs pass; a text is converted at the capability's type. A value of the wrong type or in the wrong order (`it("y", 5)`, or a `Uuid` where `Moment` is due) and an instant text with no offset get the leading inputs' errors, `TRULIC2115` or `TRULIC2105`, at the value, in an input, an expectation, a `match`, a lambda and an `is { … }` predicate. A wrong parameter value in `it(…)` now has the leading inputs' wording, which names the parameter, and an instant text with no offset at a parameter is `TRULIC2105` too: over `pure Hold(t: Instant)`, `("2026-01-20T12:00:00Z") == it("2026-01-20T12:00:00")` built and passed, and now stops. A `Collation` that `it(…)` passes is disposed when the call returns. A verify block whose `it(…)` leaves a capability out now has its "contextual default" trust entry. Naming the function under test, `Stamp("y")`, stays an ordinary call. §6.1.2.
- **A transition entry named like an imported function compiles.** `Take: Open => Shut` with the row `Take(Open) == Shut`, in a module that imports a function `Take` (by name, whole, or through an alias), stopped `trulic compile` with an internal error: "Unable to cast object of type 'QualifiedIdentifierExpr' to type 'IdentifierExpr'", and no diagnostic. The row's head now names the entry, as §3.5.1 states, in a union's block, a shape's or an entity's block and a decorating block. A call of the function inside the row, such as `Take(Open, Take(1))`, still calls the function (`TransitionEntryNamedLikeAFunctionGridTests`).
- **A `verify` row or an `example` value that calls a rejecting or emitting function is refused at the call.** `(3) == One(3) - 3`, `(6) == Two(3)`, `(One(3)) == 6`, `(6) is { N: One(3) }`, a nested `it(3)`, or a bare `it` over a function that takes no arguments, when that function rejects or emits, and `example Main { N: One(3) }` passed analysis, then stopped in the host over generated code (`TRULIC0001`, "cannot convert from 'Result<long, E>' to 'long'"), or ran and failed the row. Each is now `TRULIC2141` at the call, in the rows of a function, an alias and a `transitions` block, and so is a call that emits and a civil conversion that rejects. The message says a row has no channel for a rejection or an intent, and names the remedies: write the value the call returns, or a `match` over a one-owner call that does not emit, which is the handling form and stays legal in a row (`(6) == match One(3) { E.Zero => 0, E.Bad(w) => 0, v => v }`); over the function under test, spelled `it` or by its name, it adds a `rejects` row. A `TRULIC2141` over a callee whose clause names several owners now names the whole clause, `'E | Late'`, not only its first owner. §4.3.
- **A pattern that names an error member where no union holds it is refused at the pattern.** A `match` on a call to a function with `rejects E | Late`, or to one that rejects and emits, is not the handling form, so its arms see the success value. There, `E.Zero => 0` and `E.Bad(w) => …` passed analysis and the host refused the generated C# (`TRULIC0001`). Now, over a success value with no variants, a qualified head is `TRULIC2131` and a bare one is `TRULIC2098`; over a success value of another union, both are `TRULIC2098`. The message says that the call's rejection propagates, and to remove the arm. A payload case over any value with no variants, at the top or nested (`x: Integer` with `E.Bad(w)`, `E.Bad { Why: w }`, `Alias.Bad { Why: w }` over `type Alias: E`, or `Bad { Why: w }`), also reached the host and is now refused the same way. A match over such a call no longer reads as the outcome of the callee's first owner in a module that has no handling form, so `TRULIC2077` no longer depends on the rest of the module, and an arm after `true` and `false` over the `Boolean` success value of a callee that rejects and emits is `TRULIC2049`, as over any `Boolean`. `TRULIC2139` and `TRULIC2141` print the complete rejection clause, so a call that rejects `E | Late` names both owners. `TRULIC2028` no longer says "use match" for a call no match handles: it names the limit and the caller's `rejects` clause as the remedy. A `TRULIC2141` at the subject of such a match also states why the call has no handling form. §4.2 (`ErrorMemberPatternGridTests`).
- **A path in an `example` or a shape's or an entity's construction is `TRULIC2010`.** `example Ex { H.P: Point { X: 1 } }` and `Box { H.P: 1 }` passed analysis, and the host refused the emitted C# (`TRULIC0001`, "Syntax error, ',' expected"). Each builds its record from nothing, so no value holds the other fields of `H`. The error stands at the path, where the head is a field, and its help writes the short form `H: { P: … }` when `H` is a shape or an entity; a head the record does not declare keeps its own unknown-name error. An `init { … }` seed refused a path already, and now gives the same words as one error (it also said the field was unset). In each of these lists the path is the one error: its value takes the field at the path's end as its type, so `H.P: { X: 1 }` builds that field's record, and no slot rule judges it, so a value of another declaration there adds no `TRULIC2147`. A path in a tag's arguments (`@Owner(Team.X: "a")`), which no rule read, is the same error. §5.6, §8.
- **A docs page shows no `@Secret` value from an example's record, a tagged return or mutation evidence (#1392).** A verify row of `pure Token(n: Integer): @Secret Integer` now reads `` `1` == [redacted] `` instead of the returned value, in every comparison, forall claim and pattern, and so does a caller quote of that row on a helper's page; a rejection's payload stays shown. An example value that builds a record, such as `Holder: User { Pin: 987654, N: 2 }`, now reads `User { Pin: [redacted], N: 2 }` when `Pin` carries `@Secret` or another `blocks` tag. A mutation variant's edit, Z3's witness, the row it names and the cause read `[redacted]` in the docs where they could show such a value, including an edit that prints a value a tagged return can give (`Grant.Open(987654) -> Grant.Shut(987654)`); `mutation-baseline.json` keeps them as measured.
- **A type and a function or a transition entry of one name in one module compile.** `error F { Spare }` beside `pure F`, or `error Retry` beside an entry `Retry`, passed analysis, but `F.Spare` reached the host as "'RejectionFunctions.F(long)' is a method". The generated code now spells the type from `global::` where a function or an entry of its module shares its name. A case, an example, a record, a rejection and a pattern then name the type, for an `error`, `union`, `enum`, `shape`, `entity` or `type` alias. A call `X(a)` names the function, so an alias beside `pure X` is reached by `let v: X = a` (§3.5.1). A row of an entry that shares its name with a function or an alias was refused as a call with the wrong argument count (`TRULIC2128`); it now calls the entry. These stay refused, with or without the pair: building an enum member (`TRULIC2138`), and rejecting with a union, an enum or, in a transition, anything but an `error` (`TRULIC2004`, `TRULIC2103`) (`SameNamedTypeAndFunctionGridTests`).
- **A type named like a member of the generated code compiles.** `error Parse { Bad }` used in `type Amount: Integer check value > 0 rejects Parse.Bad` passed analysis, but the host refused `Parse.Bad` inside `Amount` with "'Amount.Parse(object?)' is a method". The same failure came from an error, an enum or a shape named like another member of the generated code: an alias's `Create`, `Value` or `Validate`, a shape's field or example, a rejection a check names inline, a case of a union (`union Pay { Card(C: Card) }`), the case `Unexpected` that an `extern` adds to an error it returns, or a member every class gets from `object`, such as `GetType`. `enum Format { Json, Xml }` failed alone, and so did a union with type cases named `Type` or `Read`, and a union that owns a `transitions` block named `Replay`, `Apply`, `IsTerminal` or `Can<Entry>`. The generated code now spells such a type from `global::`. An error named `Value`, `Kind` or `Deconstruct`, as one owner of several in a `rejects` clause or in an alias's checks, now compiles too; its variant record in `<Function>Rejection` or `CreateRejection` is `Value_`, `Kind_` or `Deconstruct_` (§4.2). **Breaking:** in a check of a shape or an entity, `rejects Kind.Bad` beside a field `Kind` and an `error Kind`, or an alias `Kind` whose checks name rejections of their own, reads the field, as in a transition, and is now `TRULIC2123`. Such a module failed in the host, or at a landing with `TRULIC3021` where the field's type has a member `Bad`, so no module that built before stops building. Rename the field or the owner. A named construction, `rejects Kind.Bad { X: 1 }`, still names its owner: an unknown member is `TRULIC3004`, not a host error. In a transition, where `error Kind` lacks `Bad`, the head gives `TRULIC2123` alone, not also `TRULIC3004`. A transition may reject with a field's value when its type is a declared error; the block's error is then the value's (see "A transition that rejects with a field's value" above).
- **Two callee checks that reject alike are one outcome to the mutation equivalence check.** A caller sees the rejection, not the check that made it, and the run compares the member and the payload. Z3 compared the check that failed first. So `Outer(a, b) = Inner(a, b) >= 0.0` over `check a >= 0.0 rejects E.Neg` and `check b >= 0.0 rejects E.Neg` stopped the build with the locked `TRULIC3024` for both transpositions, of the parameters `(a, b) -> (b, a)` and of the call `Inner(a, b) -> Inner(b, a)`: "Z3 found an input that tells the variant apart, and the run gives the same result for both there: a = -1, b = 0". Z3 now groups the inlined callee checks by the member they reject with, across every callee and call site, as the run does. It compares the payloads field by field, whichever two checks fail first, and widens an Integer beside a Rational in one field. So both variants are proved equivalent. A different member or payload is still disproved with a `rejects` row, and the run confirms it (`MutationProofAndEquivalenceTests.Equivalence_TransposingOverTwoCalleeChecksThatRejectAlike_IsProved`, `…RejectApart_IsDisproved`, `…CalleeChecksOfOneMember_AreOneOutcomeAcrossCallees`, `…TheFirstFailureAcrossInterleavedMembers_IsCompared`).
- **A message written beside a rejection with no fields is no payload to the mutation equivalence check.** `check a >= 0 rejects WireId.OutOfRange("first")` emits `WireId.OutOfRange`, which drops the message. The run and Z3 read `"first"` as a payload. A transposition over two such checks (`"first"`, `"second"`) was then told apart where no row can, and the build failed with `TRULIC3017` and the row `(-1, 0) == ___`. Both tiers now read a payload by one rule (`RejectionForms.PayloadOf`): a member with no fields has none, and a positional payload must write one value per field. The variant is proved equivalent (`MutationProofAndEquivalenceTests.Equivalence_TwoCalleeChecksThatNameOneAliasRejectionWithMessages_AreOneOutcome`).
- **A payload field takes the type its own module declares.** A module that imports `error E { Bad(Place: Point) }` and declares its own `shape Point` passed analysis with `E.Bad(Point { X: 1 })` or `E.Bad { Place: Point { X: 1 } }` in a check, a `reject`, a row, a transition's check or `otherwise rejects`, and in a body; the host refused the emitted conversion (`TRULIC0001`). Each is now `TRULIC2147` at the value, as an argument of the wrong declared type already was; `Lib.Point { … }` builds the field's type. The typing pass judges this once, at every position a value fills a slot (§3.15.5): a field built or updated with `with` at any depth of its path, an element, map entry or map key a `with` path rebuilds (`o with { Items[0]: Point { X: 1 } }`), a map literal's key, the value of a type case (`Payment.Point(…)`) and a transition target that enters a type case. So does a stored `Map` whose key or value is the other declaration (`Map<String, Lib.Point>` returned as a `Map<String, Point>`), also inside an `Option` or a `List`. The path, key, target and stored-map forms also reached the host. A function row's `is { P: Point { … } }` field of the other `Point` was a failing row and is now `TRULIC2147` too. A refusal inside a `Some` or a `map` callback now stands at the value inside it, not at the whole `Some` or call, and `TRULIC2132` names both types by module when they spell alike.
- **A bare rejection head in a function's or an extern's check, or in a `reject`, names the member of the one channel that carries it.** Under `rejects E`, `check a >= 0 rejects Zero`, `rejects Neg(a)` and `reject Zero;` passed analysis, and the host refused the emitted C# (`TRULIC0001`, "The name 'Zero' does not exist"); so did an extern's check over `Result<Integer, E>`. Each now names the member of the one channel of the clause that carries it, every channel included (`rejects E | F`, `rejects E.Zero`, `rejects WireId.OutOfRange | E`), and runs. Two channels that carry it are `TRULIC2170`, and none is `TRULIC3004`; so is an extern's check that names a member its `Result` error does not carry, bare or under another error, `Result<T, ExternFault>` included, where the host refused the emitted C#. A bare verify row resolves in every channel too: under `rejects E | F`, `(5) rejects Spare` names `F.Spare`, where it was `TRULIC3004` against `E` alone. A bare member of a built-in error (`reject SkippedByDaylightSaving;` under `rejects DaylightSavingFault`) resolves, where the host refused it, and a bare braced row of an `ExternFault` member (`Unexpected { Detail: "x" }`) no longer reads as an undefined type (`TRULIC2001`). A call whose name is also a function's (`rejects Neg(a)` beside `pure Neg`) is `TRULIC2003`, where the host refused the emitted call. A transition's `check` and `otherwise rejects` refuse every bare form with `TRULIC2095`, as a fact's check does. A qualified head is judged in the scope of the module that writes it, its qualifier and type as one owner: under `import Lib as L { Other }` beside the module's own `error E { Zero }`, `check a >= 0 rejects L.E.Zero` (or `Probe.Lib.E.Zero`) under `rejects E` passed analysis as the module's `E.Zero`, and the host refused the emitted C# (`TRULIC0001`). The import list leaves `E` out, so the qualifier does not bring it in: it is now `TRULIC2001` at the head in a check, a `reject` and an extern's check, as a row already was. An owner the import does bring in, outside the clause (`L.Fault.Zero`), is `TRULIC3004` naming both owners, and a row that expects it fails. Where no clause closes the set, a command's check or `otherwise rejects`, a decorating block's check and an alias's or a record's check reached the host (`TRULIC0001`) with an owner the import does not bring in, and with a member the owner does not declare (`L.Fault.Nope`, `E.Nope`, `Nope.Zero` in an alias); each is now `TRULIC2001` or `TRULIC3004` at the head. **Breaking:** a record's check that names an owner nothing declares, such as `rejects AdHoc.Bad("must be positive")`, compiled as a name no clause, row or arm could match; it is now `TRULIC2001`, so write the bare inline form `Bad("must be positive")` or declare the error (§3.3). A self-qualified inline name is the same undeclared owner: inside `shape Item`, replace `rejects Item.Negative("…")` with the bare `Negative("…")`. An alias row that names an unknown owner is `TRULIC2001`, as other rows are, where it was `TRULIC3004`. A body value `Unexpected { … }` stays `TRULIC2001`: the name is an `ExternFault` member only in a rejection. A call to a function whose clause names several owners has no handling form yet (§4.2). §4.2 holds the table.
- **A rejection that names a member with fields must write its payload.** Over `error E { Neg(At: Rational) }`, `check a >= 0.0 rejects E.Neg` passed analysis, and the host refused the emitted C# (`TRULIC0001`). The same held for a check on an alias, a shape, an arrow or a fact, and for `otherwise rejects`. Each is now `TRULIC2157` at the member, as a `reject` statement already was: ``write `E.Neg(…)` ``, or the braced form for two or more fields. A `rejects` row may still name the member alone.
- **An earlier alias check no longer guards a divisor in a later one (#1360, soundness).** `Parse` runs every alias check, so `type Spread: Integer check value != 0 … check 10 / value > 1 …` divided by zero in `Parse` on `0`. The later check is now `TRULIC2053`. **Breaking:** guard in the same check, as `check value == 0 || 10 / value > 1`.
- **`o.Value` needs a guard, and a guarded `o` reads as its value (#1360, soundness).** `o.Value` threw on `None`, a fault outside the closed defect set, and a `forall` claim over it was reported as proven. Now `o.Value` on an `Option` is the error `TRULIC2186` unless a guard proves that `o` holds a value: `o != None` or `o == Some(…)` in an enclosing `if`, after an early return, in a function's earlier `check` (not a shape's or an alias's), before `&&`, in an `if` expression or in a claim's `where` filter, the facts the divisor guard reads (`TRULIC2053`). Under the guard a bare `o` reads as its payload where a payload is wanted, so `if (o == None) { return 0; } return o + 1;` compiles, a member the payload answers reads on it (`s.Length` under `s != None`), and a `let` over a guarded read carries the guard. `o` still fills an `Option` slot, a comparison with an `Option`, a `match` subject and a place no slot types (an unannotated `let`, a list element) as the `Option`. `.Value` on a `Result` is `TRULIC2186` always. Z3 encodes neither `None` nor `Some(…)`, so a claim over a guarded read stays undischarged, not proven. Over `type Maybe: Option<Integer>`, `m.Value` is now the `Option<Integer>` (it was typed as the payload). **Breaking:** an unguarded `o.Value` no longer compiles; add a guard or match `Some(x)`.
- **A function body with a path that returns nothing is `TRULIC2185` (#1355).** An `if` without `else`, an empty block, a `match` arm with no `return`, or a last statement such as a `let` ended the body with no value. Analysis passed it and the host refused it (CS0161) at a line in a generated file. Now the error is at the function and names the path: ``Function 'Sign' can end without a value: the `if` at line 12 has no `else`, so the body ends when its condition is false.`` A statement `match` whose arms all return now compiles when an arm ends on an `if` whose two branches return; the emitter read only a last `return` and left the host a path after the match (`BodyEndGridTests`). §4.2.
- **A field name is checked in every list that writes one (#1356, #1357, #1358).** A `with` over any value, a shape or entity construction, an `is { … }` expectation, an arrow's or a fact's `with` and a tag's arguments named an undeclared field without a Trulic error, and the host refused the emitted C#. It is now `TRULIC2010` at the name, at each segment of a path, with the declared fields and a "did you mean". A field written twice in any list (those, a variant payload, a pattern and an `example`) is `TRULIC2036` at the second, which names the first; a variant payload and a pattern used to keep one of the two values in silence, and a set field plus a path through it (`In: …, In.A: 1`) counts as twice. One rule (`FieldNameAnalyzer`) reads every list, and the grid `FieldNameGridTests` crosses each position with each mistake. §5.6, §6.3.1.
- **A Z3 verdict no longer depends on when the .NET garbage collector runs (soundness).** The Z3 encoder knew a term by an id that Z3 gives to a new term once the old one is freed, so after a collection it could refuse a provable landing (`Z3 does not read how the host rounds …`) or assume a computed value's range as if it were an input's, which could report a failing claim or a reachable overflow as verified (`EncoderTermKeyTests`).
- **A table runs as a `match` does, and a dead row no longer fails in C# (#696).** A row that the rows above it already cover was still emitted, and C# refused it (CS8510). The emitted code now leaves that row out. `TRULIC2013` now reports every row after the rows that cover each value: after a total scalar row such as `(String { Length: n }, _)`, after both Booleans, after both cases of an `Option`, and after a numeric cover. The row can still fail the build in `trulic compile`. Where the proof encodes the row's patterns (a Boolean, a number, or a `String` literal), the row's reachability claim fails, and elsewhere it is refused. In a transition or an alias check every row after the covering rows is a failed claim. A table tests its rows in order and throws `Non-exhaustive match` when none holds, so a table that only Trulic sees as complete, such as every case of a union, compiles without a C# warning.
- **A scalar field pattern takes a head that is an alias of the scalar at its position (#696).** Over a `DisplayName` position (`type Name: String`, `type DisplayName: Name`), `Name { Length: n }` and `DisplayName { Length: n }` read the member as `String { Length: n }` does, in a `match` arm and in a `table` cell. A sibling alias head (`type SiblingName: String`) or a narrower one (`DisplayName { … }` over a `Name` position) passed check and produced C# that did not compile. It is now `TRULIC2147`, and no coverage warning follows from it. A pattern with no head whose every field binds, `{ Length: n }`, now closes a match.
- **A counterexample over a variable divisor names only the inputs (#1261).** Z3's own value for a division by zero no longer shows as a binding beside the inputs (`/0 = …, a = 35, b = 1000` is now `a = 35, b = 1000`; `RoundingTieGridTests.AVariableDivisorCounterexample_NamesOnlyTheInputs`).
- **The refusal census places a landing that leans on the host's rounding.** When a landing's or an arrow's counterexample leans on a value the host rounds past what a `Decimal` holds, the landing gate refuses it with `Z3 does not read how the host rounds …`. No `RefusalCause` matched that sentence, so a corpus row from either site failed `RefusalCensusTests.EveryDemandRow_NamesExactlyOneCause`. The census now counts it under `InexactDecimalArithmetic`, the cause of the proof tier's refusal of the same model, and a fixture drives each site through the engine.
- **A bare variant of a generic union compiles at every slot that states its type.** `let b: Box<Integer> = Empty;`, `return Full(3);`, `Read(Empty)` and a bare variant in a list, a record field, a `match` arm or an `if` branch passed check and emitted `Box.Empty` without type arguments, which C# refused (CS0305). The code-gen rewrite writes the union in, and that write-in now reads the type of the name it replaces, so it emits `Box<long>.Empty` as the qualified spelling does. A `match` pattern over a generic union another module declares (`Box.Empty =>`, `Full(v) =>`) also emitted the union without type arguments and now spells its instance. `GenericVariantSlotGridTests` crosses the slots with both variant shapes and both spellings, and the declaring module with the spelling of the value and of the patterns.
- **A payload field may take the name of another case of its union.** `union Status { Payload(Value: Integer) Carry(Payload: String) }` passed check and failed C# (CS8866): the case's record bound its positional `Payload` to the union's factory `Status.Payload`. The same held for a field named `Variants`, `Parse`, `ParseDraft`, `ParseAt` or `Command`, and for a transition parameter named after another transition. The field now declares its property, which hides the member. One rule now names every field of a positional record: a shape's or an entity's field, a case's payload field and a transition parameter. A name the record declares (`Equals`, `ToString`, `Deconstruct` and the others) cannot sit beside it, and `GetType`, `MemberwiseClone` and `ReferenceEquals` are reserved, because hiding them would break `x.GetType()` in host code. Each is `TRULIC2169` at the field or the parameter. Before, a case field, a shape or entity field named `GetType`, and a transition parameter such as `toString` passed check and failed C#. `VariantFieldNameTests` names a field after every member of each emitted record.
- **A name written decomposed (NFD) is reported and fixed where the source has it.** An identifier reads in NFC, so a decomposed name is wider in the source than its value. Several positions were computed from the value's length, and they fell short. `trulic compile fix` then made no edit for an old member spelling after such a name in a type-headed path (`Stätüs.Öpën.text`) or in an expectation (`is { Nämë.length: 2 }`), and none for a PascalCase parameter. It also left the end of a decomposed `namespace` operand behind (`ng`). An unknown member, the underline of a value name, a duplicate row label and an ambiguous bare variant, and the editor's hover on a fact group's head, were short as well. A positional or capability input a verify row supplies twice (TRULIC2181) was underlined to the width of the parameter's or capability's name instead of its own, with a composed (NFC) name too. An ambiguous bare variant written with a named payload (`Öpën { Item: 1 }`) was underlined through its closing brace, and an old member spelling in a nested expectation chained with `||` (`Child: { Nämë.length: > 1 || < 3 }`) was neither reported nor fixed, in either spelling. The parser now records where each name is written, and every one of these reads that place. `NameSourceWidthTests` crosses each site with the composed and the decomposed spelling.
- **A written `forall` binding type now shadows a same-named parameter in Z3 (#1309).** Z3 used the parameter's type for the binding domain, alias checks, and outcome witnesses. It could prove a false claim after a binding widened an alias, or reject a true claim after a binding narrowed to one. Z3 now uses the written type first, as the typing pass and sampler do. A row argument still lands on its parameter slot before the call, so both proof tiers exclude values the slot's alias or record checks reject.
- **A proof assumes the alias checks its inputs' types bind, not the ones their names find (#1276).** A claim over an imported `Stock` whose base is the library's `Qty` assumed the claim's module's own `Qty` when it declared one, and a field typed by the library's `Qty` did the same, so a claim that held only over the local alias's values read `Verified`. The proof, the reachability domain and a field read now take each alias's checks along the chain each module that writes a hop binds. A check of another module's alias that calls a function or reads any name besides `value` is not read in the claim's module: the claim is `Unverified`. A union payload's alias checks are read the same way. An input whose alias chain ends at another module's record, and a field, payload or type case of such a record, is refused when the claim's module gives that record's name a declaration that does not read alike (another field set, other field types, or an entity of another identity): the encoder reads a record's fields and equality by its name.
- **A function verified only by `forall` claims is a function under verification (#1276, Codex 4430721018).** Its body is branch-instrumented as one with rows is, so coverage keeps a claim's proof and sample credit per outcome: a proven claim whose `where n >= 0` reaches the `else` side credits that side and its line, the `then` side reads uncovered, and both outcomes are in the Cobertura `branches-valid`, where the claim credited every line of the body and the decision was no branch line. Three other rules that asked whether a function has rows now ask whether it has a verify block: two co-located modules whose manifests clash are `TRULIC2045` when one verifies only by claims (it emits a manifest too, which clashed as `CS0101`), `fulfills` on a function verified only by a claim is no longer `TRULIC2025` ("no verify blocks"), and a foreign variant in a claim row of a module with no other code is `TRULIC2099`.
- **A lowered error no longer stops a build before it runs anything (#1276).** The runner stopped on every analysis error at its raw severity and applied `trulic.json`'s `diagnostics` overrides only to what it printed, so a project that lowered an error (`"TRULIC3001": "warning"`) evaluated nothing and passed, a wrong row in another function included ("Build passed (0 rows evaluated …)"). The run now stops only on an error the project leaves one: a lowered or silenced code is reported at its configured severity and every row and claim runs, so the wrong row fails the build; an error left an error stops the run as before. A code that means the program could not be built or run cannot be lowered (`TRULIC0001`, the generated C# does not compile; `TRULIC3004`, a rejection outside the declared set; `TRULIC3012`, an extern's implementation file is missing): the override is refused with `TRULIC4006` and the code stays an error, since lowering it passed a build that ran nothing. So a build that carries verify rows or claims and ran none of them always fails. The same holds where the raw severity was read for that question: the editor's live verification (which now reads the workspace's `trulic.json` and runs every entry again when that file changes, over the modules it holds then, so an edit or a close made meanwhile stands), the mutation step, whose every variant was rejected as ill-typed by the lowered error, so no survivor was reported, and `compile fix`, which left every dead outcome in place beside a lowered error, so `compile fix --check` passed where `compile` failed on it, and the build-time source generator, which emitted no C# and no verification manifest for such a project (an error in `trulic.json` itself still stops it, as it stops `compile`). A function verified only by a claim now runs end to end under a lowered `TRULIC3001`, and its proven claim credits only the outcomes its domain reaches.
- **The editor reads `trulic.json` severity overrides (#979, #1276).** The language server applied no `diagnostics` override, so a code a project silenced was still underlined, and a lowered one (a `TRULIC3022` kept on purpose) still showed as an error. Every diagnostic it publishes now passes the loader's overrides, as `trulic compile` applies them.
- **An extern's `Result<T, E>` gives `Unexpected` only to the error `E` resolves to (#1014).** The variant went to every error named `E` in the build, matched by name, so a module that declared its own `error E` and imported neither the extern's module nor the error's module still gained `Unexpected` in its emitted C# and its docs. `E` now resolves from the extern's module as its own code resolves it: its own error of that name, then an error that an import reaches, or the import that a qualifier names. In this repository, `Examples.Governance.SecurityError` no longer shows the `Unexpected` that `Standard.Security`'s externs gave it. `CSharpEmitterTests.AnExtern_InjectsUnexpected_IntoNoErrorThatOnlySharesItsName`.
- **A mutation variant that edits an expression-bodied method splices again (#1014).** The schema turned `=> n * 2` into a block whose `return` had no space after it, so the scope's schema did not compile and each of its variants compiled on its own. The report did not change; only the speed did. `MutationSchemaTests.AnExpressionBodiedMethod_DispatchesFromTheBodyItBecomes`.
- **A guard restates a check only where it names what the check names, and Z3 never reads an imported check's call as the importing module's function (#751).** An imported alias's `check Good(value)` calls its own module's `Good`. In a module with a `Good` of its own, the guard `if (Good(n))` spelled the same text and discharged the landing without Z3, and Z3 read the check's call as the importing module's `Good`, so a landing the run then refused was proven. Each name the check writes must now resolve to the same declaration at the guard, and Z3 reads such a call as no function of the importing module: the landing is `TRULIC3020` unless it is otherwise proven or the clause carries the rejection. §3.3.
- **A generic transition owner's entries re-check what its type argument holds (#751).** `BoxTransitions.Clear<Account>` passed no walk for `T`, so an `Account` a host broke with C# `with` inside a `Box<Account>`, or handed as a command's `v: T`, reached the transition unchecked. Every generated shape, entity, union and alias whose values can hold a record with checks implements `Trulic.Runtime.IRechecked`, and a generic entry walks its state and each argument of a type parameter through it at run time (`Trulic.Runtime.EntryVerify`, new runtime API, not for host use). §3.6.
- **A `with` over a value with no fields is `TRULIC2010` (#751).** `n with { X: 1 }` over an `Integer`, a `String`, a list, a map's entry, an option, an enum, a whole union or an alias over one passed analysis and failed the host compile (`TRULIC0001`). Over a union the help names a case to match and copy. §5.1.
- **An extern's record result is re-checked before Trulic reads it (#751).** A host body may build a shape or an entity with a C# `with`, which runs no check, and the Z3 tier read the result as passing its checks. The extern's wrapper now walks its result, at any depth (a bare result, an `Option`'s value, a `Result`'s success), and a record whose check fails is the extern's `ExternFault.Unexpected` with `ExceptionType` `Trulic.Runtime.RecordValidationException`. §4.1, ADR-0005.
- **A binding or a field whose type is an alias over a record is drawn within the alias's checks (#751).** The sampler drew it within the record's checks only, so a claim the alias's checks make true failed on a value the alias refuses. A check the sampler cannot read leaves the claim unanswered, never drawn from the wider domain.
- **A record's counterexample shows each input it needs (#751).** A `TRULIC3020` shows the payload field a fact's arrow reads (`evt.Amount = -1`) and the field a `with` keeps that the failing check reads (`a.Limit = 0`), and one at a transition arrow is reported with its file. An example the build reads says once that it is not valid, then the check's message or the check it fails. A guard does not restate a check over a field a nested `with` path rebuilds, and no remedy spells that field bare.
- **An arrow's guard does not restate a check over a field the arrow rebuilds without a value (#751).** A transition arrow guarded `when Home.City != ""` that sets `with { Home.City: city }` was proven to keep `check Home.City != ""`, since the check read `Home` as the record had it before the update; `Move("")` then built a record its guard refused. A field a nested `with` path rebuilds, and the state an inherited arrow enters, now restate nothing, on an arrow as on a function's `with`: such a check is left to Z3, which does not read the update, so the arrow is `TRULIC3020`, and its remedies spell no guard over the field before. §3.6.1.
- **A record a nested or an indexed path rebuilds re-runs its checks, and owes the gate's proof (#751).** `ledger with { Items[0].Balance: -1 }` rebuilt the item with C#'s `with`, which runs no check, so an `Account` whose `check Balance >= 0` failed reached Trulic code unchecked, whether or not the ledger had checks; a map entry's path and a nested path under an item did the same. Each record a nested or an indexed path rebuilds is now re-checked where it is built and keeps its throw, and the build reads it as a landing of its own type: a constant that fails a check is `TRULIC2173`, and one the gate does not prove is `TRULIC3020` at the path, on a function's `with` and a transition arrow's nested update alike. A guard over the old list no longer restates the outer record's check over the list an indexed path rebuilds. §3.3.
- **Z3 reads a member of a member as the field of the type the first member holds (#751).** Over an imported `Holder` whose `Owner: Person` is its own module's `Person`, `h.Owner.Age` read the proving module's `Person`'s `Age`, so a claim false of every valid holder was proven. The field index is keyed by the type a receiver resolves to.
- **An alias's checks and its chain are read off the type a name binds to (#751).** A payload field or a type case of an imported union carried the checks of the importing module's alias of that name, so a false claim over it was proven; an imported alias chain walked through a local alias that shares a link's name, so a legal widening was `TRULIC2093`; and a divisor an imported type case binds was `TRULIC2053` under the local alias's checks. Every tier now reads the first link by the type it binds to.
- **A type case's binder is a table column (#1241).** Over `union Pick(Years)` with `type Years: Integer`, a `Years y => table (y) { … }` arm with a comparison row, `(> 1) => 2`, switched on the alias record rather than the value it holds, and the build failed in the generated C# ("A constant value of type 'Years' is expected", `TRULIC0001`). The column reads the value the alias holds, as a parameter of that alias does, in the module that declares the union and in one that imports it.
- **A field named like its union type reads its case in a check (#751).** Over `Phase: Phase`, `check N > 0 || Phase == Phase.Open` read `Phase.Open` as a member of the field, and the check's satisfiability failed to encode (`TRULIC8001`). The case is read as the case, as the host reads it.
- **The gate and the sampler read an imported type as its own module declares it (#751).** An imported record's `Amount: Signed` was drawn, and assumed by Z3, with the checks of the importing module's own `Signed`; its `Owner: Person` with those of the importing module's `Person`; a `let` typed off an imported function's result as the importing module's alias of that name; and each link of an alias chain after the first (an imported `type Mid: Base`) as the importing module's `Base`. A claim false of a valid record was proven, a sampler reported counterexamples no valid record can be, and an inhabited alias was reported empty. Each type is now read by the declaration the binder resolves, in the module that writes it; and a check of another module that calls a function is read by neither tier as the importing module's function of that name. §6.10.
- **Three refusals name the fault where the C# build failed or a call error stood (#751).** A field named like a member of the record it emits as (`Create`, `Parse`, `Equals`, `ToString`, …) is `TRULIC2169`; a `with` over an alias over a record is `TRULIC2010`, with the help to bind the record first; and an inline rejection named like a function the module calls bare (`rejects Neg("…")` beside `pure Neg`) is `TRULIC2003`, in place of two `TRULIC2115`s at the rejection.
- **A list literal, a `Some`, a `None` and a stored list or option at an alias over a container reject through the clause that carries the rejection (#751).** Each was emitted as a plain conversion, so a failed check threw `AliasValidationException` in a function whose `rejects` clause carries its rejection, and a row such as `(1) rejects Tagged.Untagged` reported `TRULIC3021`, at a `let`, a `return`, an argument, a record field and a `List<Integer>` value landed at a `type Tagged: List<Integer>`. Each now lands as a scalar does. And `None` at an alias over an `Option` emitted the alias's own `default`, which runs no check, so a `None` its checks refuse reached the host as a valid value; it now converts from the base and runs every check.
- **An alias that names itself inside an `Option` or a `Result` past a list or a map loads in the host (#751).** `type Pile: List<Result<Account, Pile>>`, `type Pile: List<Option<Pile>>`, `type Ledger: Map<String, Result<Integer, Ledger>>` and `type Stack: List<Layer>` over `type Layer: Option<Stack>` passed analysis and compiled, but the .NET runtime refused to load the generated record struct ("invalid self-referential generic field"), so the host failed with a `TypeLoadException`. Such an alias now keeps its value behind a reference (a `StrongBox` field) and stays a value: `Equals`, `GetHashCode`, `Value`, `Deconstruct` and `default` read as before. An alias that names itself through a list or a map alone (`type Pile: List<Pile>`) emits as before. §3.3.
- **Comparing an alias that names itself no longer crashes the build (#751).** `p == q` or a verify row's expectation over `type Pile: List<Option<Pile>>` read the alias's element types without end, and `trulic compile` died of a stack overflow, as did every other host of the analysis. A recurring alias is now read by its name.
- **A calendar member beside a value named `d` compiles (#1249).** `StartOfMonth`, `EndOfMonth` and `DaysInMonth` lowered through a pattern that bound `d`, so a rule with a parameter or a `let` named `d` failed in the generated C# (CS0136).
- **A comparison on a deep expectation path reads the member it names (#1249).** `is { In.S.length: > 0 }` and `is { In.Items: { length: > 1 } }` read the member of `In.S`, not of the whole path, which the typing table had stored at the same place: the row was `TRULIC2122` ("not a member of 'Integer'").
- **The formatter keeps a nested comparison pattern (#1249).** `is { Size: { Width: > 3 } }` printed as `Width: _ > 3`, which reads as another pattern.
- **An `is { Head: { Qty: 2 } }` expectation reads a declared field named like a built-in member (#1249).** The verification manifest gave every hop of the nested path one source span, so the field read was typed as the subject.
- **A declaration named after a member of the C# type it emits as is `TRULIC2169` (#1241).** `shape Equals`, `entity Parse`, `union GetType { … }`, `error Variants`, `enum ToString` and `type Value: Integer` passed check and failed in the generated C# (CS0542, or CS0119 for a member inherited from `object`); so did a field named after its own shape or entity (`shape Code { Code: String }`) and a payload field named after its case (`Spot(Spot: String)`, CS8866). Each is now `TRULIC2169` at the declaration or the field. Each kind's list of names sits beside its emitter, and a test compiles every name against the emitted type, so the list follows the emitter; the lists are in §2.3. A trait holds none of these names. A `transitions` block's members count too (#744): a shape, entity or union whose block generates the nested `Command` union may not be named `Command`, and a status-column union may not be named `Name` or `Parse`. A transition named after the `{Name}Transitions` class its entries sit in is `TRULIC2104` with the other generated names. The diagnostic's constant is now `HostMemberName`.
- **`JsonSerializer` writes a shape's or an entity's map field in the form `Parse` reads (#1241).** The host wrote a `Map` as an array of `{ "Key": …, "Value": … }` objects, which `Parse` refused and `JsonSerializer` could not read back. A field whose type holds a map (`Map<…>`, `List<Map<…>>`, `Option<Map<…>>`) now carries a JSON converter that writes an object keyed by each key's text, each value in the form its parser reads, as the wire form of a union with type cases does, and reads it back through the field's parser; a text the parser refuses is a `JsonException` naming the field, and an optional map that holds none is `null` both ways. A generic shape's or entity's map field is written the same way, through a converter generic over the type parameters the field's type uses, in declaration order, that a factory closes over the field's type arguments, and through a converter that is not generic when the field's type uses none (`Counts: Map<String, Integer>` in `shape Box<T>`): a value of a type parameter is written and read as `JsonSerializer` writes and reads the type argument, and `Parse` reads it with the parser passed for it (§3.6, §3.9.6).
- **A transitions block's host API compiles on a union with type cases and on a type named after an `object` member (#1241, #744).** A union with type cases that declared a `transitions` block was read as a status column, and its `Name` switch failed in C# (CS8121); it is none, since a type case holds a value, and its `Can`, `Apply`, `Replay` and `IsTerminal` read each state through the value it holds. `Replay` from a creation command kept its state as `T?`, which is `Nullable<T>` for the struct such a union emits as, and failed to compile; it keeps a flag instead. `Apply` spelled each command as a bare type pattern, which C# reads as an expression first, so a shape or entity named `GetType`, `MemberwiseClone`, `ReferenceEquals` or `Finalize` with a block failed (CS0119); each command is now a declaration pattern (§3.6.1).
- **Rename and member completion read patterns and arm binders (#1241).** Renaming a field now also rewrites it where a pattern writes it, in a type case's destructure (`Card { Number: n }`), one nested in a held shape's field (`Holder { Inner: Card { Number: n } }`), an inline case's (`Cash { Amount: a }`) and a `table` cell's, and renaming an inline case rewrites the head of such a pattern; a same-named field of another type is left alone. Before, the pattern kept the old name and no longer compiled. After a `.`, completion offers the members of the expression the typing pass types there: a name a type case or an inline case binds (`Card c => c.`, `Cash c => c.`), a destructured name (`Card { Owner: o } => o.`), a field read off another (`card.Owner.`), and an entity's fields, which were not offered anywhere.
- **A type case's destructured fields keep their tags (#1241).** `Card { Number: n }` over a `union Pay(Card, Invoice)` read the case's stand-in in the union, which declares no fields, so `n` lost `Card.Number`'s `@PII` and an `@Public String` function could return it without the declassification diagnostic. A destructure now reads the fields of the shape or entity the case holds, as the typing pass records it, in the module that declares it, nested record patterns included (`Holder { Inner: Card { Number: n } }`). The editor's references and rename read a case's binders the same way: `Card { Owner: o } => o.Name` and `Card c => c.Owner.Name` are renamed with `Person.Name`, as an inline case's binder already was (§9.3).
- **The value a type case holds ranges over what its type admits (#1241).** The proof tier read the value a type case holds as a free value of its base sort, so over `union Only(Positive)` the arm `Positive n` let `n` be any integer: a `check match Held { Positive n => n <= 0 }` reported its shape inhabited though no run can build one, a `forall` claim `(a) > 0` was refuted with `a = Positive 0`, and a guarded chain's `otherwise` was reached by a value no run has. The held value now carries its declared type's facts, as an inline case's payload field does: its width, the checks of a refined alias it is, the checks of the fields read off a shape it is, and those of what a union it is holds in turn. A value the body builds into a case is what the body put there, and assumes nothing (§6.9).
- **A counter-example shows what a union input's case carries (#1241, #744).** A `forall` counter-example named a union input by its case alone, so `a = Integer, b = Integer` refuted `a == b` without saying which integers. It now shows the case's values where the model gives them: `a = Integer 2`, `a = Card { Number: 10 }` for a type case over a shape, `reply = Text { Size: 4 }` for an inline case's payload, in the message `trulic compile`, the editor, JUnit and TRX show, and as a variant with those fields in the structured witness. A value the model cannot show (a held union with a payload) is left out, and the case is named alone. A union the claim builds from its input no longer lists its case constructor (`mk_Only_Integer`) as a binding. A guarded chain's fallthrough witness shows a union input's case values the same way (`delay = After { Seconds: 0 }`). A shape or entity input is now shown by the fields the claim reads off it (`w = Window { A: 0, B: 1 }`, nested records too) in place of the solver's projection functions (`Field_A = 0`), which named no input and gave a single value when two inputs of one type were read (§6.9).
- **A proof compares two values of a union with type cases by the values they hold (#1241).** The SMT tier read a type case as a payload-free variant, so two values of `union Held(Integer, String)` that were the same case were equal to it whatever they held, and `verify "every pair" forall (a, b)` over a function returning `a == b` was proved. Two such values are now equal when they are the same case and the values they hold are equal under the held type's declared equality, so that claim is refuted, and a held type whose equality the tier cannot state, or that holds the union again (`union Link(Node) { End }` with `shape Node { Next: Link }`), refuses the comparison. The proof tier's recursive-type check now follows a type case as it follows a variant's field, so such a union is a recursive type to it (§3.7.5).
- **A map keyed by a shape or a union crosses the boundary (#1241).** At the boundary such a key is the JSON text of its own form, a `Map<Point, String>` key being `{"X":1,"Y":2}`. `Parse` and `ParseDraft` read that text, where they refused every such key as `InvalidFormat`, and the JSON form of a union with type cases writes it, where it wrote the host's `ToString()` of the key, which nothing read back (§3.9.6).
- **A `check` condition, a `when` guard, an `if` condition and an operand of `&&`, `||` or `!` are `Boolean` (#744, #996).** A condition of another type, in a function's, an alias's or an arrow's `check`, a match arm's guard, an arrow's guard, an `if` statement or expression, or a Boolean operator, passed analysis and failed in the C# compiler (`check value` over an `Integer` emitted a negated number, CS0023). It is now `TRULIC2004` at the condition: "A `check` condition must be a `Boolean`, but `value` has the type `Integer`". An alias of `Boolean` is a `Boolean`. `probes/996-check-condition-is-never-boolean` moves to this error.

- **A rejecting function called on a value compiles (#1241).** `let safe = n.Risky();` and `return n.Risky() + 1;`, where `Risky` rejects and takes `n` first, passed analysis and the emitter declared the unwrapped call `Result<var, E>` (CS0825), because the typing pass gave the call on a value no type; it now types it by the callee's success type, as it did the same call written `Risky(n)`. With value names lowercase this is the only spelling of a call on a parameter.
- **A declared value at a built-in slot, and the reverse, are refused at check (#1241).** `return Status.Pending;` in a function that returns `Integer`, an `Integer` where a shape is required, a shape where a `List` is, `s == 1` over a union and `return p;` at an `Option<P>` slot all passed check and failed in the C# compiler (CS0029, CS1503). Each is now `TRULIC2147` at the value, and a built-in value at an `Option` slot is `TRULIC2115`; the message says to write `Some(…)` (§3.15.5).
- **A lambda parameter spelled like a capability is the parameter (#1123, #1241).** `xs.any(CauseId => CauseId == "x")` in a function that declares `using [CauseId]` read the capability inside the lambda, and the C# compiler refused the program (CS1503), in a body and in a guard alike. The emitter now reads what the typing pass resolved each name to (§3.15.10).
- **A module-qualified call is not read as a local variant (#733, #1241).** `Test.Lib.MakeWrong(n, 2)`, a call to a function of module `Test.Lib`, was read as a positional construction (`TRULIC2067`) when a local `union Lib` declared a variant `MakeWrong` with two fields: the rule read only the last two segments of the target. It now reads what the typing pass resolved the whole target to (§3.15.10). A bare call that a function of the same name answers, such as `return Kept(n);` beside `pure Kept(…)`, is that function at every slot, in the editor's hover as in the program, and the union a bare variant value is written with is the typing pass's answer.
- **A pattern is checked against the position it matches (#680, #842, #880, #1241).** A literal of another scalar in a nested payload (`V { N: Some(true) }` at an `Option<Integer>` field), at a field typed by an alias the module does not import, a destructuring head of another shape (`T { … }` over an `S`), a list literal and a function call in a pattern position all passed check and failed in the C# compiler (CS0029, CS8121, CS0426, CS0246). Each is now refused at the pattern: `TRULIC2101` for the literal, `TRULIC2147` for the head, `TRULIC2158` for the list and the call. An arm the emitter drops after a wildcard stays as it was. Probes 680 (three), 842, 880 and `990-alias-bound-payload-literal` move to these codes, and `990-same-named-union-literal-refusal`, whose `TRULIC2101` read the payload type from the consumer's own same-named union, now compiles and runs: each pattern reads its slot's type from the typed table, in the module that declares the union (#644).
- **A branching value in a `rejects` payload is checked as a body's value (#1118, #1241).** `(0) rejects Bad { Code: match true { _ => "text" } }` at an `Integer` field passed check and failed in the host (CS0029); each result of the branch is now checked against the field, `TRULIC2115` here.
- **A value is checked against every slot the typing pass gives it (#763, #961, #989, #996, #1241).** A quotient at an imported union's payload field typed by an alias the consumer also declares, a quotient at a byte string member's count in a `check` clause, a number as a `check` condition, a text at a payload field typed by an alias over `Decimal`, and an alias passed where another alias goes all passed check and failed in the C# compiler (CS1503, CS0023, CS0029). Each is now one error at the value: `TRULIC2076` for the quotient, which says to round it, `TRULIC2147` for the alias, `TRULIC2115` otherwise. A comparison pattern over a `String` or `Boolean` subject is `TRULIC2101` (CS8781), and a built-in constructor call such as `Instant("…")` in a pattern is `TRULIC2158` (CS0246). A qualified call `Signal.Ready(…)` through an import that exports `Ready` names the function even when a local union `Signal` declares a `Ready` variant. Probes 763 (three), 794, 961, 989 and 996 (two) move to these codes.
- **A brace-form variant of a generic union infers its type arguments, and every payload is checked against the instance (#1241).** `Full { V: n }` and `Pair.Both { X: n, Y: "x" }` pinned nothing, so analysis passed them and the C# compiler refused the program (CS0305); they now take their type arguments from the slot or, by field name, from their fields, as the call form does, and a brace pattern over a generic union binds each field at the instance's type. A hole inside a payload or a generic shape's field (`[]`, `[1]`, `None`, `Some(…)`, `Map { }`, a nested construction, a bare `{ … }`) is emitted at the instance's type argument: `Bag.Items([1])` at a `Bag<Integer>` built `TrulicList.Of<T>(1)` (CS0246). A payload the instance's field refuses (`Full(Item { Name: "a" })` or `Full { V: "x" }` at a `Box<Integer>`) passed analysis and failed in the C# compiler (CS1503); it is now refused as for a union that is not generic, `TRULIC2147` for a declared value and `TRULIC2115` for a scalar of another kind.
- **A transition row head that names no entry of its block is `TRULIC2157` (#743, #1241).** A row of a `transitions` verify block whose head names no transition the block declares passed analysis and failed in the C# compiler (CS0117); the error names the entries the block declares. Probe 839-a-transition-row-head-that-names-no-entry moves to this code.
- **`==` on a trait-typed binder is `TRULIC2079` wherever the binder comes from (#1121, #1241).** The rule read operand types from its own scope of names, which knew parameters, fields and calls, so `Some(x) => x == x` over an `Option<Auditable>`, the same in a `table` row, and `xs.any(x => x == x)` over a `List<Auditable>` passed and compared two trait views by reference in the host. It now reads each operand's type from the typing pass.
- **A text expectation at an alias over a timeline type compares at its base (#796, #1241).** `("…") == "2026-01-01T00:00:00Z"` for a function that returns `type Stamp: Instant`, and `== "PT2H"` for one that returns `type Window: Duration`, passed analysis and failed in the C# compiler (CS0030): the verification manifest compared both sides as `string`. It now compares them at the base's host type. Probe 796-alias-over-a-timeline-type moves to clean.
- **A selectively imported type is typed in the module that declares it (#648, #856, #953, #1241).** `row.Code < "M"` over a library's `type Flag: String`, beside the consumer's own `type Flag: Integer`, failed in the C# compiler (CS0019); a library's `type Flag: Bit` over its `Bit: Boolean` returned at an `Integer` beside the consumer's `type Bit: Integer` failed with CS0029 and is now `TRULIC2115`; a field path through an aggregate the consumer cannot name is typed by the same table.
- **A state diagram shows exactly the union's states (#790).** The emitter styled a forbidden edge with `linkStyle`, which only flowcharts hold: the state grammar read the line as the extra states `linkStyle`, the edge index and `stroke`. It also declared each state with `state X`, which declares nothing, so a variant no transition names disappeared. States are now bare ids, and a forbidden edge is marked by its `[forbidden]` label alone.

- **A `match` in a lambda body is checked as one outside it, and `TRULIC2097` leaves a guarded match to the guard-cover proof where that proof answers it (#610, #605).** `xs.filter(x => match s { "a" => true, "b" => false })` over a `String` is `TRULIC2102`, a union match there that misses a variant is `TRULIC2077`, and a guarded `String` or `Boolean` match there is `TRULIC2097`, as each is outside a lambda. Neither `compile check` nor `compile verify` reported them before, and an uncovered value threw at run time. The subject is typed by the lambda's own scope. A guarded match in executable code over a name in scope (not a `let`) whose type is `Integer`, `Int32`, `Int64`, `Decimal` or a union, directly or through an alias, whose patterns are `_`, numeric literals or variants (unqualified, or qualified by the module, the import's alias or an alias of the union) whose bindings are of built-in number or `Boolean` fields and whose guards are comparisons and connectives over the subject, its arm's numeric or `Boolean` bindings, other names of number or `Boolean` type and literals, with no arithmetic, is no longer `TRULIC2097`: `trulic compile` proves it total or fails it, so `match n { _ when n >= 0 => …  _ when n < 0 => … }` compiles. The proof reads each name as a value its type holds at run time (its alias's `check` clauses, its integer width, the `Decimal` magnitude), so the refined-alias repro of #605 (`1 => …  2 => …  _ when p => …` over `type Small: Integer check value >= 1 && value <= 2`) and `_ when n < 3000000000` over an `Int32` are Verified. A record field of an integer width is bounded the same way in every proof. Every other guarded match keeps `TRULIC2097`, because the proof cannot answer it: an enum subject, a subject or guard name whose alias has a `check` clause outside the guard forms, an alias subject or guard name whose chain names another type in the module than its author declared (a same-named local type or union), a guard that reads a name of another type or uses another form (a call, arithmetic, a `String`), a comparison pattern, a literal inside a payload pattern, a path guard, a match after a function's first `check` clause, a subject or guard name read elsewhere in the same root, a `let`-bound subject or guard name, a `verify` row and an `example` value.
- **A branch beside a typed operand of `==` is judged result by result (#749).** `n == (if (p) { n } else { label })` over an `Integer` and a `String` is now `TRULIC2116` at `label`; before, `compile check` accepted it and the C# compiler refused it. The same holds for a `match` or `table`, inside a `Some`, in either order, and beside a rounded value or a quotient. Numbers of two widths among the results still compare.
- **A U+2028, U+2029 or U+0085 in doc text no longer breaks the emitted C# (#923).** C# ends a `///` line at each of these characters, so the rest of a `///` doc comment or `rationale` line compiled as code. The XML-doc escape now writes them as character references.
- **The last open slot-typing gaps of #1035 are closed (#1208, #1209, #1211, #1212, #1213, #1217, #1218).** A slot declared in another module is judged against the declaration it names there, so a caller's own `Item` at an imported function's `Item` parameter, or an imported `Item` result at the caller's `Item` parameter, is `TRULIC2147` and names both types by module (`Lib.Items.Item`, `App.Cross.Item`), where the host refused it (CS1503) (probe `1208-a-same-named-shape-of-another-module`). A constant at a parameter of an alias declared in another module is judged at the width that alias is, so `L.Take(300)` with `type Count: Byte` and `Take(c: Count)` in the library is `TRULIC2142`, whether or not the caller declares its own `Count` (CS0031 before). A member read through an alias over a shape or an entity reads the base's field, at any depth of aliases and in a callback, so `b.Payload` over `b: IntBox` with `type IntBox: Box<Integer>` runs (it was `TRULIC2123`). Constant arithmetic past `Int64` beside a whole-number operand, `n + (9223372036854775807 + 1)` or `n < 9223372036854775807 + 1`, is `TRULIC2142` and names the `Decimal` that holds it, where the host refused it (CS0220). A `None` seed of a `fold` takes the `Option` the fold fills, at a return, an alias over one, an annotated `let` and an argument, also where the seed is an `if` or a `match` each of whose results is `None`, so `xs.fold(None, acc => x => Some(x))` at an `Option<Bill>` runs (CS0411 before); an `if` or a `match` whose results are all `None` inside another branch takes its slot too (the host refused it); a `None` nothing types, as the value of a `let` that states no type or as such a seed, is the new `TRULIC2149`. A `fold` a list of a trait targets accumulates at that list, so a step that adds another shape of the trait compiles (it was `TRULIC2132`), and a list literal a verify row expects takes the return's element (it was `TRULIC2121`). A stored list converts none of its elements through any `Option` or `List` layer, so a `List<Option<Int32>>` at a `List<Option<Integer>>` is `TRULIC2115`, where the host refused it. An unannotated `let` over a whole-number constant is an `Integer`, as the proof reads it, so `let m = 2147483647; return m + 1;` is 2147483648 where it overflowed at run time while the proof said Verified (#1211). A name of such a `let`, or arithmetic over such names, still fills an `Int32` slot where every value it can take fits, so `let n = 1; return n;` at an `Int32` runs, and so do `let n = -2147483648; return n;` and `let v = if (p) { 1 } else { 2 }; return v;` (both `TRULIC2115` before). Each step must fit the `Integer` the program computes in, so `(n + 1) - n` with `let n = 9223372036854775807` is `TRULIC2115` at an `Int32` and does not throw at run time. Arithmetic beside a value the program does not know is an `Integer`, so `let n = 1; return k + n;` with `k: Int32` at an `Int32` is `TRULIC2115` now; write `let n: Int32 = 1` there. Arithmetic over an `Int32` and an `Integer` is the wider `Integer` whichever side the wider operand is on, so `let m = k + j; return m;` and `xs.map(x => x + j)` with `j: Integer` are `TRULIC2115` at an `Int32` or a `List<Int32>`, where the host refused them (CS0266, CS0029). Each result of the step of a `None`-seeded fold fills the `Option` the fold fills, so `xs.fold(None, acc => x => Some(1))` at an `Option<Integer>` runs and `Some(300)` there at an `Option<Byte>` is `TRULIC2142`. An imported function's `List<Item>` or `Option<Item>` at the caller's own `List<Item>` or `Option<Item>` is `TRULIC2147` too, and the message names each layer by module (CS1503 before). A stored `List<Count>` over `type Count: Int32` fills a `List<Int32>` and is `TRULIC2115` at a `List<Integer>`, also inside `Option` layers (the host refused it). A field named `Value` read through an alias over a shape is the shape's field (the host refused it). The match head of probe `680-unpinned-subject-same-named-qualified-head` is `TRULIC2098` now, as the call is typed at the declaration it names. Five children were already fixed by earlier changes and are closed with their repros: #722, #784, #710, #756 and #1075.
- **The results of a branch no slot types share a type (#1216).** An `if`, `match` or `table` that nothing types (the value of a `let` that states no type, an operand of `==` beside one that types as nothing, the receiver of an intrinsic member, and a branch inside a `Some`, a list literal, a `List.Repeat` item or a `map` callback there) whose results are different declarations is `TRULIC2147`, and two instantiations of one generic are `TRULIC2146`, at the first result that disagrees. Two shapes of one trait are refused there too, until a slot of the trait is stated. The host refused each one (CS0173). An alias over a declaration and its base, at any depth of `Option` and `List`, now join at the base and run, so `let v = if (p) { ba } else { b }; v.Total` reads; an empty list beside a list that types joins at that list, also as a `let` value (it was `TRULIC2121`). Each result of a branching item added to a list that types is judged at its element (`TRULIC2132`), and a result of an operand of `==` that types as nothing is compared as the value it is inside its `Some` and list layers. The results are judged as one set, so shapes beside a trait result they declare join at the trait; a constant result of a branching intrinsic argument fits only an element it spells; a receiver a slot types is not judged as untyped; and a stored `List<BA>` or `Option<BA>` converts element by element where a `List<B>` or `Option<B>` is required. Built-in results with no common type, two scalar kinds or a `List` or `Option` of two kinds (`if (p) { ints } else { texts }`, `Some(1)` beside `Some("s")`), are `TRULIC2115` at the same positions; the host refused each one. The analysis and the emitter read one answer for the type a branch joins at, judged layer by layer, so a join that checks is one the emitter lands: numeric widths, `Byte` among them, and a `DateTime` beside an `Instant` still join as whole values; an alias over a built-in, over an instantiation (`type IB: Box<Integer>`) or over a list or option (`type Bs: List<BA>`) joins its base and runs; a `List<Integer>` beside a `List<Int64>` runs; constant payloads take part in the join, so `Some(1.5)` beside `Some(i32)` keeps `1.5` (it was cut to `1`) and `Some(2147483648)` beside `Some(i32)` compiles; and a builder of a stored container of a narrower number (`Some(small)` beside `Some(wide)` over two list widths) is refused where it failed in the host. A branch over `type A: List<A>` no longer overflows the stack.
- **A declared value fills only a slot of its own declaration (#1198, #1205, #1206, #1200).** A shape, entity, union, enum, error or trait value at a slot of a different shape, entity, union, enum or error is `TRULIC2147`, at an argument, a verify-row input, a return and a field, a `fold` step against its seed (`xs.fold(b, acc => x => a)`, each result of an `if`, `match` or `table` step read in its own scope, so a match-arm binder types as the arm binds it, and a literal seed such as `[bill]` taken at the slot the fold fills, through every fold nested in the step), and inside an `Option` or a `List` on both sides at any depth (`Some(a)` at an `Option<B>`, and each result of an `if`, `match` or `table` payload through every `Some` and list literal, `Some([if (flag) { a } else { b }])` at an `Option<List<B>>`), and each result of a branching `map` callback at the list's element; `==` between two such values is the same refusal, and an operand that branches, `a == (if (flag) { a } else { b })` or `o == Some(if (flag) { i } else { s })`, is each of its results, also when both operands branch; an enum member or an imported call at a shape slot, `Echo(Color.Red)` or `Echo(L.Pick())`, and an imported call named like a variant at another enum, `L.Pick()` beside `enum Color { Pick }`, are `TRULIC2147`, while a variant of another union at a union slot stays `TRULIC2099` alone. The host refused them before (CS1503, CS0411). A `Some(Box<Integer> { ... })` at an `Option<Box<String>>` and `b == Box<String> { ... }` with `b: Box<Integer>` are `TRULIC2146`, as a slot of another instantiation already was. A member read through a parameter or a `let` of an instantiation is typed at its argument, so `let b = Box<String> { ... }; return b.Payload;` from an `Integer` function is `TRULIC2115` where the host refused it (CS0029). A construction through an alias over a shape or an entity, `IntBox { Payload: n }` over `type IntBox: Box<Integer>` or over a plain shape, is `TRULIC2148` and names the alias call `IntBox(Box<Integer> { ... })` with the shape at the end of an alias chain (a member read through the alias is #1209), where the host refused it. A shape that declares a trait is an element of a list of the trait, so `[t].add(b)`, `[t].contains(b)` and `[t].set(0, b)` with `shape Bill : Totalled`, or with `b` of an alias over `Bill`, compile and run where they were `TRULIC2132` (probes `1198-a-shape-at-another-shapes-slot`, `1205-a-construction-through-an-alias`, `1206-a-member-of-an-instantiated-local`, `1200-a-declaring-shape-in-a-trait-list`).
- **A `Some` payload, a negated constant and a branching fold seed take their slot (#1197, #1219, #1220).** At an `Option` of a list or of an `Option`, the payload of a `Some` is judged at the payload type, as the emitter writes it: `Some(xs.fold([], acc => x => acc.add(x)))` at `Option<List<Integer>>` compiles (it was `TRULIC2121`), and `Some(if (c) { Some(300) } else { Some(0) })` at `Option<Option<Byte>>`, `Some([300])` at `Option<List<Byte>>` and `Some(xs)` with `xs: List<Integer>` at `Option<List<Int32>>` are `TRULIC2142` and `TRULIC2115` (the host refused them). A list of another element in a `Some` is refused as it is bare, so `Some(xs)` with `xs: List<Int64>` at `Option<List<Integer>>` is `TRULIC2115` now, where it compiled before. A whole-number constant in a `Some` is spelled at the payload's width, so `Some(9223372036854775807 + 1)` at `Option<Decimal>` runs (CS0220 before). A negation of constant arithmetic folds whole: `let n = -(0 - 2147483648);` is the `Integer` `2147483648` (CS0220 before). Constant arithmetic that folds to `-2147483648` is an `Integer`, as the literal is, so arithmetic over it keeps 64 bits, and `let n = 0 - 2147483648; return n;` at an `Int32` is `TRULIC2115` as `let n = -2147483648; return n;` is. An unannotated `let` over a branch of plain numbers is the type the host joins them at, so `let v = if (p) { -2147483648 } else { i32 }; return v;` at an `Int32` is `TRULIC2115` (the host refused it). A fold seed that is an `if` over `map` calls takes the fold's slot in each branch (`TRULIC2115` before). A proof reads constant arithmetic as its folded value, so `(9223372036854775807 + 1) - 1` is no overflow site, and nor is `9223372036854775807 + 1` at a `Decimal` return (`TRULIC3016` before). Constant arithmetic past `Int64` beside a `Decimal` operand or one of an alias over `Decimal`, `d + (9223372036854775807 + 1)` or `d > 9223372036854775807 + 1`, runs as a decimal (CS0220 before). Arithmetic over an `Int32` beside a constant past `int` or at `-2147483648`, `k + 3000000000` or `k + (0 - 2147483648)`, is an `Integer`, as the host computes it, so it is `TRULIC2115` at an `Int32` return, `fold` seed or `map` callback (the host refused it), and converts at run time as a `Some` payload at an `Option<Int32>`. An item a `fold` step adds takes the element of the list the fold fills, bare or in a `Some`, so `xs.fold([], acc => x => acc.add(x))` over a `List<Integer>` at a `List<Int32>`, or `acc.add(300)` at a `List<Byte>`, is `TRULIC2115` or `TRULIC2142` (the host refused it). A stored list inside `Option` layers converts none of its elements, as a bare one does, so an `Option<List<Integer>>` at an `Option<List<Int32>>`, or the reverse, is `TRULIC2115`, a parameter and `let ys = Some([1, 2]); return ys;` alike (the host refused it, CS0029); an `Option<List<Int64>>` at an `Option<List<Integer>>` is `TRULIC2115` too, as the bare list is, where it compiled before. A `Some` of constant arithmetic compared with an `Option` is judged at the element by its folded value, so `o == Some(2147483647 + 1)` with `o: Option<Int32>`, `o == Some(Some(200 + 100))` at an `Option<Option<Byte>>` and a verify row expecting `Some(2147483647 + 1)` are `TRULIC2143`, as a literal payload is (the host refused them) (#1219). A stored `List<C>` or `Option<C>` fills a slot of a trait `C` declares, `List<T>` or `Option<T>`, and also inside a `Some`, where the host refused it (CS1503) (#1220). A `Byte` element converts in no list either, so a `List<Byte>` at a `List<Int32>`, the reverse, and an `Option<List<Byte>>` at an `Option<List<Int32>>` are `TRULIC2115`, and so is an `Int32` value at a `Byte` slot (the host refused them, CS0029, CS0266). Arithmetic over a `Byte` is an `Int32`, as the host computes it, so `b + 1`, `b + c` and `-b` at a `Byte` slot, and `xs.map(x => x + 1)` at a `List<Byte>`, are `TRULIC2115`, and `b + k` with `k: Int64` is an `Int64` (`compile check` passed them before, and the host refused them). A `fold` over a stored `List<C>` seed at a `List<T>` of a trait `C` declares accumulates at `List<C>`, so its step reads `C`'s fields, and converts its result, bare, in a `Some` or as the seed of another `fold` (CS0029 before). A verify row expecting a hex value, `(0xFF) == 0xFF` at a `Byte` result, passes (it failed with equal values). A proof over an `Int32` beside a constant past `int`, `k + 3000000000`, is judged at 64 bits, as the host computes it, so it verifies (`TRULIC3016` before).
- **A value of a generic shape or entity spells its type arguments (#700).** An example of a generic declaration writes its type after its name, `example One: Box<Integer> { ... }`, and emits into a non-generic `Box` class beside the record, so `Box.One` compiles and is typed as a `Box<Integer>`. Its fields take the substituted types, so `Payload: "x"` there is `TRULIC2115`. An example without the type, or with another name or arity, and a construction `Box { ... }` without type arguments in a body, a verify row, an example value or another construction are `TRULIC2145`, where `compile check` passed and the host refused them (CS0305). A `Box<Integer>` at a `Box<String>` slot is `TRULIC2146`, where the host refused it (CS1503), and so is a `Box<Qty>` at a `Box<Integer>` slot for `type Qty: Integer`, either way round, and any built-in argument that emits another C# type (`Box<Byte>` at `Box<Integer>`, `Box<List<Integer>>` at `Box<Option<Integer>>` or `Box<List<String>>`); `Box<Int64>` still fills `Box<Integer>`. A spelled example's field values are checked at the substituted types, so `Payload: "bad"` in `example Bad: Box<Uuid>` is `TRULIC2114` where the companion threw on initialization, and a bare variant `Payload: On` in `example Ok: Box<Flag>` is accepted where it was `TRULIC2133`. A member read off a spelled example or an instantiated parameter is typed at the argument too: `return Box.Text.Payload;` from an `Integer` function over `example Text: Box<String>` is `TRULIC2115` where the host refused it, and a `match` or `table` over `let flag = Box.Ok.Payload;` or `b.Payload` with `b: Box<Flag>` qualifies its bare arms where the host refused them (CS0103). Examples of a generic `shape BoxFunctions<T>` in module `R.Box` are `TRULIC2003` against the module's `BoxFunctions` class, as is any other emitted type one module emits twice under one name, such as a non-generic `shape BoxFunctions` there, where the host refused it (CS0260, CS0101). The doc artifact (now 0.20) carries the example's `type` (probes `700-an-unspelled-generic-example`, `700-a-spelled-generic-example`).
- **Conformance to a trait is checked where a trait fills a slot (#698).** A shape that carries a trait's fields but does not declare `: Trait` is `TRULIC2144` at a trait-typed slot, in a function body and in a verify row, and as the payload of a `Some` at an `Option` of the trait or of a list of it, where `compile check` passed and the host refused it (CS1503) (probe `698-trait-argument-conformance`). A value typed by an alias over a declaring shape now fills the trait, alone or as a result of an `if` or `match`, where the host refused that too (CS1503). A `Some` of a list at an `Option` of a list of a trait takes the list from the slot, so `Some([b, t])` with a declaring `b` beside a trait-typed `t` is no longer TRULIC2121.
- **More values take the type of the slot they fill (#1035).** A decision-table row's result is a return slot: `(Ready(b)) => b` with `b: Int64` at an `Int32` return is `TRULIC2115`, as the `match` spelling is (#888). A negative literal at the exact minimum of a signed width, `-2147483648` at an `Int32` or `-9223372036854775808` at an `Integer`, emits the host's named constant at a return, an annotated `let`, a list element, an argument, a comparison operand, a `match` or `table` pattern over a value of that width, and a result of an `if`, `match` or `table` returned at the width (a literal nested inside a payload pattern is not yet named), and an integer literal past `ulong` at a `Decimal` emits a decimal constant; the host refused both before (CS0266, CS0023, CS1021) (#676). The seed of a `fold` fills the slot the fold fills, at a `List<T>`, an alias over one, or an annotated `let` in a projection handler, and its elements take the slot's element there, so `xs.fold([], acc => x => acc.add(x))` at a `List<Integer>` return runs, and a `List.Repeat(item, count)` seed or return at a list slot gives its item the slot's element, so `List.Repeat(w, 1)` with `w: Int64` at a `List<Int32>` is `TRULIC2115` where the host refused it (CS1503); an empty `[]` as the value of a `let` that states no type, directly or as a result of its `if`, `match` or `table`, or as the seed of a `fold` nothing targets, is `TRULIC2121` and names `List<T> { }`, which §3.9.8 now documents (#784). A `map` callback that gives a constant, `xs.map(x => 1)`, `xs.map(x => "2026-01-01")` at a `List<Date>` or a `table` of literals, gives a value of the list's element, and a constant the element refuses, `xs.map(x => true)` at a `List<Integer>`, is `TRULIC2115` (#1075); A whole-number constant is judged by its value against the width of the slot it fills: `256` at a `Byte`, `2147483647 + 1` at an `Int32`, `Some(300)` at an `Option<Byte>`, a verify row input past its parameter's width, and a literal past `9223372036854775807` as the value of a `let` that states no type are `TRULIC2142` (a plain literal at an `Int32`, `Int64` or `Integer` slot stays `TRULIC2054`) and name the width that holds the value, where the host refused them (CS0031, CS0266, CS0220, CS1503, CS1021); constant arithmetic in range is spelled at the slot's width, so `2147483647 + 1` at an `Integer` is 2147483648, and untargeted constant arithmetic past `int` is the binder's `Integer`, as a single literal past `int` already was (probes `1035-a-whole-number-past-its-slots-range`, `1035-b-constant-arithmetic-folds-at-int`). A constant `map` callback no slot reaches takes the binder's `Integer` element, so `let ones = xs.map(x => 1); return ones;` at a `List<Integer>` runs (probe `1075-an-untargeted-constant-map-callback`), and a declared list at a `List` slot of another built-in element, a `List<Integer>` at a `List<Int32>` or the reverse, is `TRULIC2115`, because a list converts none of its elements (CS0029 before). Four children were already fixed by earlier changes and are closed with a probe or an existing cell: a `Bytes` list in an untargeted `let` (#705), a byte list literal at an argument (#722), a `with` update against its field (#710) and a list literal in a `with { }` field (#756). A test gate now reads every value position off the AST and the positions the analyzer and the emitter type off their IL, and fails on a position neither types without a stated reason; three positions only the emitter types, among them a `Map` literal key, are listed there (`ValueSlotTypingE2ETests.EveryValuePosition_IsTypedByItsSlotOwnerOrDeclined`).
- **A whole map entry is refused in Trulic words (#1143).** The host refused each of these before. At a scalar slot, a collection or an entry is `TRULIC2115`: `return m.filter(kv => true)` from an `Integer` function, a `let x: Integer` over `m.max(…)`, `G(kv)`, and an alias slot such as `Spend(kv)` over a `Money` parameter. Against a scalar at `==` or `!=`, it is `TRULIC2116`: `kv == 1`, `kv == "a"`, `m.max(kv => kv.Value) == 1`, `xs == 1` over a `List<Integer>`, `xs.head == 1` (an `Option<Integer>`), and `xs == (a && b)`. A builder is a container too, so `return Some(x)`, `return List.Repeat(x, 1)` and `G([kv])` are `TRULIC2115`; only a list literal at a `Bytes` slot takes the slot's type. A message names an alias as the program writes it, such as `Tags` or `Money`. A time member on an entry, such as `kv.in(Zone.Utc)`, `kv.plusClamping(…)`, `kv.plus(…)` or `kv.daysUntil(day)`, is `TRULIC2111`, and an entry as the argument, as in `day.daysUntil(kv)` or `at.in(kv)`, is `TRULIC2113`. A qualified variant arm over an entry, such as `Color.Red`, is `TRULIC2131`. A literal arm over an entry, a shape or an entity, such as `match kv { 1 => … }`, is `TRULIC2101` (#1065). A member other than `Key` and `Value`, such as `kv.Year`, is `TRULIC2122`, not the vague `TRULIC2123`. A diagnostic writes a module's own `Entry<A, B>` as the program writes it, and no longer describes it as a map entry.
- **An entry field of a type parameter is `TRULIC2089` (#1149).** `kv.Value + 1` and `"a" + kv.Value` over a `Map<String, T>` in a check of a generic shape reached the host (CS0019). They are `TRULIC2089` now, as `Item + 1` over a field `Item: T` is, in a callback at any depth and in a `Some(e)` arm.
- **`TRULIC2054` judges a constant inside a callback (#1150).** `Counts.all(kv => kv.Value < 3000000000)` over a `Map<String, Int32>` and `Xs.all(c => c < 3000000000)` over a `List<Int32>` get the warning, as `Count < 3000000000` over a field `Count: Int32` does. This holds in a nested callback, in a callback over a `String`, and in the checks of a shape, an entity, a function and an alias.
- **Alias mixing judges the element of a container (#1151).** `List.Repeat(p, 1) == List.Repeat(m, 1)` and `Some(p) == Some(m)` over `type Price: Decimal` and `type Money: Decimal` are `TRULIC2093`, and `Option<Price> == Option<Decimal>` is `TRULIC2094`. This holds for the element of a `List`, the payload of an `Option` and the key and value of a `Map`, at any depth, and through an alias over a container such as `type Wrapped: Option<Money>`. The host refused them before (CS0411, CS0030). A list literal, `List.Repeat(…)` or `Some(…)` against a declared operand converts each element it holds to the declared element type. Only a widening to an alias on the element's chain is legal: two distinct aliases are `TRULIC2093`, and a narrowing (`Some(d) == o` over an `Option<Price>` with `d: Decimal`) or a widening to the base (`[p] == ds` over a `List<Decimal>`) is `TRULIC2094`. A narrowing threw at run time before when the value failed the alias's check. A constant, signed or computed, takes the element type and is not judged. A declared container inside a builder is not converted, so its elements compare as two operands do. Two aliases on one chain that compare, not convert, still reach the host (`probes/1158-a-container-of-aliases-on-one-chain`).
- **A `Some` or `None` pattern over an alias of an `Option` matches the base `Option` (#1146).** Over `type MaybeStatus: Option<Status>`, a chain of aliases, or an alias in a nested payload (`Option<MaybeStatus>`), `match m { Some(Status.Draft) => 1  _ => 0 }` compiles and runs. The host refused it (CS0117, CS8121). `Some(Some(_))`, `Some(None)` and `None` together close an `Option<Option<T>>`, also through an alias of the payload, and an arm after them is `TRULIC2049`. A `None` pattern on a field typed by an alias of an `Option` compiles too.
- **Four pattern forms over a union or an enum run or get a Trulic diagnostic (#1130).** A value path rooted at a parameter or a `let`, such as `h.St` over a `Status` subject or `h.Count` over an `Integer` subject, is `TRULIC2131`. A shape or entity destructure types each field: `Holder { St: Status.Draft }` runs, and `Holder { St: Channel.Web }` is `TRULIC2098`. A bare enum member over an alias of the enum (`Web` over a `Via`) runs. The host refused all four before (CS9135, CS0029).
- **The Color Color rule covers a value that wraps its union (#1127).** Over `Status: Option<Status>` or `Status: List<Status>`, `Status.Draft` and `Status.Ready(2)` name the variant, in a value and in a pattern. Analysis refused the value (`TRULIC2123`, `TRULIC2002`), and the host refused the pattern (CS1061). An alias over the wrapper, and an alias in its type argument, count too. When the wrapper answers the member itself, such as `Status.Value` over `Status: Option<Status>` with a variant `Value`, or a field `Draft` of a generic shape, the path has two readings and gets `TRULIC2130`. A verify input `Some(Status.Draft)` at an `Option<Mode>`, where `type Mode: Status`, lands at the alias and runs (it was CS1503). A variant of another union there stays `TRULIC2099`, which names the parameter and both unions.
- **A list in a branch takes the slot type, two lists of constants compare, and an alias value compares with a constructed one (#1139, #1141, #1145).** Each branch of an `if` and each arm of a `match` at a list slot takes the slot type, at any depth: `return if (c) { xs } else { [] };` compiles. When both operands of `==` or `!=` hold only constants, the element types of both sides join, and a part that no element gives a type takes `Integer` (§3.7.5): `[None] == [Some(1)]` compares as `List<Option<Integer>>`, and `[] == []` as `List<Integer>`. Two numbers join only when their types are the same, and a declared operand gives its type, so `[1] == [1.5]` does not widen to `Decimal`. `x == Mode(Status.Draft)` over a `Mode`, where `type Mode: Status`, compares two `Mode` values, at the top level and inside a callback. The host refused all three before (CS0411).
- **A list literal and `List.Repeat` take the element type of their slot (#1132, #1135).** At a `let`, a verify row argument or expectation, a `return`, a call argument, a field of a construct expectation, an element argument of an intrinsic (`xs.add([None])`) and an operand of `==`, the slot gives the element type. The slot can be an alias over a `List`. Two lists compared with `==` take one element type, and a list over a declared value gives it before a list of constants. `[None]` in a `List<Option<Integer>>` slot gave a null array at run time ("Value cannot be null (items)"). Now it holds one `None`. `List.Repeat(0, 4)` in a `List<Integer>` slot gave a `List` of `int`, and the host refused it (CS1503). Now it gives a `List<Integer>`.
- **A member after an intrinsic call result is judged on every spelling (#1105, #1106).** The call form of a zero-argument member gives what its parenless form gives, so `xs.length().keys`, `r.text().keys` and `b.length().keys` over a `Bytes` get `TRULIC2122` instead of a host error. `s.contains(x)` and `s.toLower(l)` have a result type, which the intrinsic policy states by receiver kind, in the table that also gives the result of `get`. A call on a path from a declaration's example (`Holder.Sample.Value.plus(c)`, `Holder.Sample.Value.take(1)` over a `Bytes`) and a time component on one (`Holder.Sample.Value.Year`) read as on a value.
- **The receiver rule judges a receiver that has no declared name (#1133).** `TRULIC2122` reads the type of the receiver from the binder. So `m.count(kv => kv.Value.length == 1)` over a `Map<String, Integer>`, `o.Value.keys`, `xs.head().Value.keys` and `(if (c) { s } else { s }).keys` are `TRULIC2122`; the host refused them before (CS1503, CS1061). A conditional or an indexed receiver of a kind that does not carry the member moves from `TRULIC2120` to `TRULIC2122`.
- **A path from a declaration's example reads the same through an import qualifier or alias (#1138).** `Probe.Lib.Holder.Sample.S.length().keys` and `L.Holder.Sample.D.plusClamping(CalendarDuration.Months(1)).keys` are `TRULIC2122`, and `L.Holder.Sample.D.plusClamping(CalendarDuration.Months(1)).Year` compiles and runs. Before, the first two failed in the generated C# (CS1061), and the third was a false `TRULIC2123`. A user function called on a path from an example (`Holder.Sample.Name.Twice()`), or a chain of them (`h.NameOf().Twice()` on any root, a parameter included), compiles and runs; the host refused the single call before, on the bare root too, and a chain crashed analysis on a parameter root.
- **A path whose root names an example in two ways is refused (`TRULIC2130`, #1153).** Under `import Probe.Lib as Wrap`, with a local `shape Wrap` that declares `example Holder`, `Wrap.Holder.Sample.S` reads the local example `Wrap.Holder` and the imported example `Holder.Sample`. Analysis took the local reading and the emitter took the imported one, so the host refused the program (CS0029). Now the path gets `TRULIC2130` through each spelling of the import, in a value, a `verify` row, an `example` value and a `match` or `table` pattern. When only the local example exists, the emitter now reads it too; before, it read the imported type and the host refused the program (CS0117). **Breaking:** rename the type, or the import alias when only that alias spells the qualifier.
- **A rule judges a field of a map entry as a value (#1136).** A rule that reads the declared base or the declared name of an operand or a receiver types a receiver that has no declared type by its bound type, and reads its base from that type rather than from its name in the module. So over a `Map<String, Date>`, `m.count(kv => kv.Value.in(Zone.Utc) == kv.Value)` is `TRULIC2111`, and `kv.Value.plusClamping(CalendarDuration.Months(1)).Month == 2` and `kv.Value.plusClamping(…).text.length == 10` compile and run. Before, the first and the third failed in the generated C#, and the second was a false `TRULIC2123`. The same holds for `kv.Key`, for `e.Value` in a `Some(e)` arm, and for a conditional receiver: the time-member, time-arithmetic, scalar-arithmetic, equality, rendering, rejection and literal rules judge them, and a `Duration` field scales and a `Date` field takes a string literal. A negated `Duration` field is `TRULIC2107`; it ran to a wrong result before. `kv.Value < "c"` over a `Map<String, String>` orders two strings (it failed in the generated C#), a mix of two distinct aliases on an entry field is `TRULIC2093` or `TRULIC2094`, and an `Integer` field at an `Int32` slot is `TRULIC2115`. A time member on a receiver with no declared type has a type in an unannotated `let`. **Breaking:** a `rounded Floor to 0` division of an `Integer` entry field inside `sum` with a `proof` was refused with `TRULIC3006` and verification passed; it is now `TRULIC3007`, as the same `sum` over a `List<Integer>` was, and verification stops. The refusal reasons for a `rounded HalfUp` and a `Decimal` division of an entry field now name the operand type.
- **`Some(e)` of a value has the type `Option<T>` (#1131).** `let o = Some(xs.last); o == Some(Some(4))` failed in the generated C# (CS0411), because the binder gave `Some(e)` no type. A typed `Some(…)` lowers at its element type, so `let o = Some(1 + x)` over an `Int32` compares with `Some(4)`. It compiles and runs now, with `==` and `!=`, over each element kind. A constant payload still takes its type from the other operand.
- **A diagnostic describes a map entry in words (#1126).** No program can write the entry type, so a diagnostic no longer prints `Entry<String, Integer>`. It says "an entry of a `Map<String, Integer>`", "an `Option` of an entry of a `Map<String, Integer>`" or "a `List` of entries of a `Map<String, Integer>`" in `TRULIC2100`, `TRULIC2106`, `TRULIC2107`, `TRULIC2117`, `TRULIC2120`, `TRULIC2122`, `TRULIC2125`, `TRULIC2126` and `TRULIC2132`. A lambda in a message and in the generated docs is written out (`m.max(kv => kv.Value)`), not as `<LambdaExpr>`, and a `TRULIC2107` remedy starts with a capital letter.
- **`TRULIC2120` names a call-result receiver as written (#1110).** It named one `column`; it now names `xs.map(…).head().Value`.
- **A comparison of an `Option` value with `Some(…)` compiles (#1104).**
  `xs.last == Some(4)` passed analysis, and the host refused the generated C#
  (CS0411), because `Some(4)` lowered to an `Option<int>`. Now `Some(…)` takes
  the `Option` type of the other operand. This applies to every intrinsic with
  an `Option` result (`last`, `head`, `firstOrNone`, `min`, `max`, `get`), to a
  function that returns an `Option`, and to an element of each kind: a scalar,
  an alias, an `Option` (`Some(Some(4))`), a shape, a union and a `List`. It
  also applies to an alias over an `Option`. The binder now types `get` on a
  `List`, a `Map` and `Bytes`.
- **A string literal is legal at an intrinsic argument slot of a scalar that it
  spells (#1115).** `at.add("PT1H")` adds one hour, and
  `days.contains("2026-01-20")` over a `List<Date>` tests that day. The
  lowering parses the literal as it does at a `let`. A literal whose text names
  no value of the scalar stays `TRULIC2132`, and the message now says why.
  Only a bare literal spells the scalar: `at.add("PT" + "1H")` stays
  `TRULIC2132`, and `let d: Duration = "PT" + "1H"` now gets `TRULIC2115`
  where the host refused it (CS0029).
- **A `Some(x)` arm over a call subject types its binding (#1103).** `match xs.min(r => r.Score) { Some(e) => e.Score ... }` got a false `TRULIC2123`, because the binder typed the payload only when the subject was a bare name. The binder now types the subject, so the member on `e` is judged over the element.
- **Four analyzers read a node kind that the emitter lowers with one they
  already read (#690).** A capability that heads a dotted name in a `when`
  guard (`owner == CauseId.text`) now gets `TRULIC2085`, as `Moment.in(z)`
  does. A field path compared with a literal that its integer type cannot
  hold (`check Inner.Count < 2147483648`, `check o.Count > 2147483647`) now
  gets `TRULIC2054`, as a bare field does, and each operand takes the type its
  own scope gives it, so a lambda parameter or an arm binder that shadows a
  field no longer gets a false `TRULIC2054`. A guard binder spelled like a
  capability (`Wrap(CauseId) when CauseId == "x"`) no longer gets a false
  `TRULIC2085`, and an `if`-reject guard that reads `CauseId.text` no longer gets
  a precondition advisory. A trait-typed constructor or named-record `table` row
  binding compared with `==` now gets `TRULIC2079`, and a row or `Some(x)`
  binding of another type that shadows an outer trait-typed name no longer does
  (a trait-typed `Some(x)` payload is #1121). The language server
  refuses to rename an entity when a qualified arm head (`Outcome.Done(ProductId)`),
  a named-record sub-pattern or a `table` row binds the name of its identity
  field.
- **A bare variant value takes its union from the slot it fills (#1116).**
  `return Nothing;` and `Holds(3)` passed `compile check` and failed in the
  host compiler (CS0103). The compiler now qualifies a bare variant from the
  position it fills: each slot `TRULIC2099` reads, an operand of `==` / `!=`
  compared with a union-typed value, and the expected side of a verify row. A
  slot whose union does not declare the variant is `TRULIC2099`, as for the
  qualified spelling. A position that gives no single union, such as an
  un-annotated `let`, is the new `TRULIC2133`, which names the unions that
  declare the variant. Two programs that compiled before are now refused: a
  bare named-record construction in such a position (also as a `fold` seed
  whose result goes to an un-annotated `let`), which the emitter lowered by the
  first union that declares the name, and a foreign bare named record on
  the expected side of a verify row, which compiled and failed the row at run
  time and is now `TRULIC2099`. Rename and find-references in the language server follow
  the same resolution, and a bare event in a projection verify row now credits
  its handler (§3.5.1).
- **A bare name over a subject with no variants is refused (#674).** `match n
  { m => 1 _ => 0 }` over an `Integer` passed `compile check` and failed in the
  host compiler (CS0103, or CS0150 when `m` is a parameter): Trulic has no
  binding pattern, so the name is a variant reference that nothing answers. It
  is now refused with `TRULIC2100` in `match` arms and `table` cells, over a
  built-in, a shape, an entity, or an alias over one of them. A subject that
  may be a rejecting call, or a `Result` value, is not judged (#860). One
  spelling compiled before: the subject's own shape or entity name (`Box =>`
  over a `Box`) lowered to a host type pattern that matched every value. It is
  now refused too, with a message that says to write `_`. The taint rule no
  longer binds such a name to the subject's tags, so it cannot hide an outer
  tagged name.
- **`TRULIC2131` reads three more positions, and a variant in an `Option` payload runs (#1108).** A value path in a `Some(…)` payload, over an alias whose base a selective import hides, and over an intrinsic result such as `s.length` passed `compile check` and failed in the generated C# (CS9135, CS0029). Analysis now refuses each with `TRULIC2131`; the subject's type is the binder's. A `Some(…)` inside a variant payload, and a payload inside a `Some(…)`, are judged too. A value path rooted at a declared example, over a union or an enum, at any position, is refused with `TRULIC2131`, and a variant of another union in a `Some(…)` payload with `TRULIC2098`. `Some(Status.Draft)` over an `Option<Status>`, `Some(3)` and `Some(-3)` over an `Option<Amount>` with `type Amount: Integer`, and `Channel.Web` over a `type Via: Channel` subject also failed in the generated C# (CS9135). They now compile and run.
- **A qualified name in a pattern over a subject with no variants is refused (`TRULIC2131`, #1080).** `match n { Holder.Sample.Count => 1  _ => 0 }` over an `Integer` passed `compile check` and failed in the generated C# (CS9135, CS1061 with an intrinsic segment, CS0029 for a variant of another union). Analysis now names the pattern, the subject and its type. Only programs the host already refused are affected.
- **A qualified pattern head names a union declaration, not a name (#680,
  #696).** `Holds(Inner.Box(r))` over a field of a dependency's `Inner`, written
  in a module with its own `Inner`, compiled and matched the dependency's
  variant. It is now refused with `TRULIC2098` at the top level and inside a
  destructuring pattern, in `match` arms and `table` rows, where the subject
  types. A type alias in the head now names the union it renames, so
  `IA.Box(r)` over an imported alias compiles instead of failing in the host
  compiler. A qualified nullary variant inside a destructuring pattern
  (`Holds(Inner.Empty)`) now compiles, and is refused with `TRULIC2098` when it
  names another union.
- **Collection calls that only the host refused (#750 review).** A collection
  member called with the wrong number of arguments (`xs.map()`) and a
  predicate that returns no `Boolean` (`rows.filter(row => row.Name)`) now
  fail analysis with `TRULIC2120`, which names the member and what it takes,
  instead of failing in the generated C#. An alias of an alias now converts to
  every type in its chain as well as from it, so a selector that returns a
  two-hop alias totals as its base.
- **Source coverage credits a line only to the rows that ran it (#1281).** A `check` line counted every executed row; it now counts the rows that reached it, so a row the first clause rejects does not count on the second clause, and a row whose input fails its alias before the call counts on no line. A `rejects` row whose body ran counted on no body line unless it passed a decision; it now counts on the lines it ran, through the end of the statement it rejected from, where a match arm that is not a block is a statement of its own. A row that returned from a match arm counted on the lines after the match; it no longer does. A row a `check` rejected counted on the body when the clause called another instrumented function; it no longer does. A row that calls the function twice, on two paths, counts on a line only when one of its calls ran it, and a call that left from a statement before a decision later in that statement does not count on the decision.

### Changed

- **Every outcome of a body needs a row that takes it (`TRULIC3005`, #302).** The obligation was a count, `1 + floor((TCC − 1) / 4)` distinct traces, which rows that all took one path could meet. Now every outcome of every decision in a body (an `if`'s sides, a `match` arm, a `when` guard's sides, a `table` row) is taken by a `Verified` row whose recorded path takes it, a proven `verify … forall` claim that reaches it, or a sample, and `TRULIC3005` (renamed from `InsufficientHappyPathDistinctTraces` to `UntakenOutcome`) names each one that is not, at its line, as it is written: ``Classify: arm `0 => "zero"` (line 10) is reached by no verify row`` (`OutcomeObligationTests.OneRowOfATwelveArmMatch_NamesTheElevenArmsNoRowTakes`, `OutcomeObligationTests.EachKindOfOutcome_IsNamedAsWritten`). A `Failed` row is credited by the coverage report and not by the obligation (`OutcomeObligationTests.AFailedRow_IsCreditedByTheReport_AndNotByTheObligation`); a dead outcome (`TRULIC3022`) owes no row, nor does the side of a last arm's guard that would leave an exhaustive match (`OutcomeObligationTests.ADeadOutcome_OwesNoRow`, `OutcomeObligationTests.TheSideThatLeavesTheMatch_IsDead_AndOwesNoRow`). It stays band 3 and overridable (`OutcomeObligationExitCodeTests.LoweredToAWarning_TheBuildPasses_AndStillNamesTheOutcome`). A public function still owes a happy-path row of its own (`TRULIC3001`).
- **Cyclomatic complexity is strict McCabe over the Trulic source, and sets no count (#302).** `CyclomaticComplexity.Of` replaces TCC: 1, plus 1 per `if` / `else if`, per `when` guard and per `&&` / `||`, plus `arms − 1` per `match` and `rows − 1` per `table`; a table used to add nothing (`CyclomaticComplexityTests.CC_TableExpression_AddsRowsMinusOne`). Language reference §6.6.2.
- **Mutation leaves out the variants inside an untaken outcome (#302).** A variant in code that runs only when an outcome `TRULIC3005` names in the same build is taken (a then or else block, an arm's body, a table row's result) is not generated, since no row reaches it, and the baseline records nothing for it. The rows hash the baseline stores for the declaration folds in the outcomes left out, so when that set changes (a row takes one, or `trulic.json` switches `TRULIC3005` off) the declaration is measured again (`MutationGateTests.ADeclarationMeasuredWithoutAnUntakenArm_IsMeasuredAgain_WhenTheArmIsNoLongerLeftOut`). An outcome enters it by its decision's place among the declaration's syntax, so an edit that moves the outcomes' lines and nothing else, above the declaration or a comment inside it, does not (`MutationGateTests.AnEditAboveADeclarationWithAnUntakenArm_DoesNotMeasureItAgain`, `MutationGateTests.ACommentInsideADeclarationWithAnUntakenArm_DoesNotMeasureItAgain`); the editor's hover, which does not know the left-out outcomes, reads `mutation pending` for a declaration measured that way. A guard leaf, and an arm's pattern and guard or a table row's patterns, run whether or not the outcome is taken, so their variants are judged as before (`MutationRunnerTests.AVariantThatARowRuns_InsideAnUntakenOutcomesDecision_IsMutated`). Code no outcome's span holds that runs only after one is taken is left out with it: the statements after an `if` whose then block leaves the function need its false side, and a guard leaf after `a &&` needs `a` true (after `a ||`, false) (`MutationRunnerTests.AVariantAfterAnExitOrAShortCircuit_NeedsTheOutcomeThatLeadsThere`); the row pre-filter of every mutation run reads the same spans, so a row that tries an arm it does not take now judges a variant of that arm's pattern (`MutationRunnerTests.AVariantOnAnUntakenArm_IsNotInTheReport`, `MutationGateTests.AVariantOnAnUntakenArm_IsNotMutated_AndTheBaselineRecordsNothingForIt`). `trulic compile` runs the mutation step on a build whose only errors are `TRULIC3005`.
- **This repository's CI no longer merges the Trulic source-level report into the C# coverage totals (#1275).** `TRULIC3005` gates the `.trulic` sources in the build; the report is uploaded as the `trulic-source-coverage` artifact (`WorkflowCoverageMergeTests.TheTrulicSourceReport_IsUploaded_AndLeftOutOfTheMerge`), and the three policy-corpus tests that failed on an unhit policy line are retired.
- **The mutation step of `trulic compile` runs each variant over its scope (#1014, ADR-0037).** The scope is the mutated module, every module that imports it (an extern module whose host C# names it counts as one), every module those import, and the module of each extern whose `Result` error gives an error of the scope its `Unexpected` case. A variant's analysis and landing proofs read the scope alone, and so do its emit, compile and rows, except that a variant whose scope has extern host C# compiles and runs over the whole system, because host C# can name any module. The variants of one scope share one compiled assembly. A row outside the scope whose subject only shares a function's name with the mutated declaration no longer counts among the variant's oracle rows. Such a row cannot reach the variant, so it changes only the counts, and a variant whose only candidate rows were such entangled rows is now Indistinguishable instead of NoIndependentOracle. Extern host C# and the outcome cache are judged per scope, so the stdlib's extern modules no longer send every variant of the root system to its own compile, and a variant outside their scope is cached. On 4 cores, a cold full sweep of the root system (`trulic compile --update-baseline` with no baseline file, 547 variants) takes 109 s instead of 1439 s; `mutation-baseline.json` does not change.
- **Every Trulic host runs the server garbage collector (#1014).** `src/Directory.Build.props` sets `ServerGarbageCollection`, so `trulic`, the language server and the test hosts write `System.GC.Server: true` to their runtime config. Analysis, emit and Roslyn allocate on every core at once, and the workstation collector stopped them. On 4 cores the full sweep above dropped from 121 s to 95 s (measured before the scope took in host C# and extern errors), a cold `trulic compile` of the root system with its baseline from 22.8 s to 21.2 s, and the sampled E2E suite from 9 min 46 s to 6 min 49 s. Peak memory of the full sweep does not rise (1.75 GB, against 1.8 to 1.9 GB). `ServerGcTests`.
- **A shape's or an entity's checks guard every construction, fail-fast (#751).** The record a shape or an entity with checks emits runs them in its positional constructor: the first check that fails throws `Trulic.Runtime.RecordValidationException`, which carries that check's typed rejection (`Rejection`), its identity (`RejectionKind`) and its message, as `AliasValidationException` does for an alias. A Trulic record literal, an example, a host `new` and System.Text.Json each build only a valid value. `Account.Create(…)` takes the same fields and returns `Result<Account, E>`, with `E` chosen as for an alias's `Create`. A Trulic `with`, in a body or in a `transitions` arrow, re-runs every check. `Parse` still reports every failure, and `ParseDraft` still builds a draft the checks refuse. A host C# `with` copies the record without running a check. **Breaking:** the accumulating instance `Validate()` is gone; read `Create` where a host wants the rejection rather than the throw, and `Create` is now a name the record holds (§2.3, §3.6).
- **A generated entry re-checks every record the host hands it (#751).** A host C# `with` copies a record without running its checks, so each public function (and the facade, which calls it) and each transition entry (`Name`, `Can<Name>`, `Apply`, `Replay`, `IsTerminal`) re-runs the checks of every record it receives before it runs, the state included: fail-fast and deep, through a field's record, an `Option`, a `Result`, each item of a `List`, a `Set` or a `Map`, a union case's payload, a generic record's type argument and an alias that names itself. A function whose `rejects` clause carries the failing check's rejection returns it as its `Result`'s error; any other entry throws `Trulic.Runtime.RecordValidationException`. A call from Trulic goes straight to the function's internal body (`F__Body`), since every record Trulic builds passed the guard, so a pass that calls a function once per item of a list checks the list once, not once per call; a call the emitter does not route there (a contextual function called as a member) reaches the public `F` and gets the same result. A function or a transition that receives no record with checks emits as before. §3.6.
- **A record built from values that fail its check does not build (#751).** `TRULIC2173` covers a shape's and an entity's checks as it does an alias's: a record literal, a `with` over the fields it sets, an `example`, an `init { … }` seed, a transition arrow's `with { … }` and a verify row's input, in a `rejects` row too (no boundary refuses a record a row builds), whose values fail a check are an error at that value, naming the check and its rejection (`` `Account { Balance: -5, Limit: 2 }` is not a valid Account: it fails `Balance >= 0 - Limit` (Account.Overdrawn) ``). The build reads a list literal's `Length`, also where an item is no constant, and its `contains` of a constant, for an alias over a list as well. A check that reads a field the build does not know, or calls a function, leaves the value to the gate. §3.3.
- **The sampler draws shapes and entities, keeping only records their checks admit (#751).** A `forall` claim over a record that Z3 refuses was refused at the binding for want of a generator (`TRULIC3008`); it is now sampled. Each field is drawn from its type's generator, a nested record to a depth of three, a `List` field with up to three items, a generic record at its arguments, and a record is kept only when its checks pass. A cross-field check is filtered under a budget of 256 draws per binding per case; a case the budget cannot fill is left out and counted on the row, and a claim no case reaches is refused as before. A field with no generator refuses the binding with the field named. The interpreter builds a record from a literal and a `with`, reads fields and a list's `Length`, compares records by declared equality, and runs a record's checks where a literal or `with` stands, as the host's guard does. §6.10.
- **Every example and every `init { … }` seed is judged (#751).** An example or a seed the build cannot decide from constants, one that calls a function (`Balance: Neg(5)`), reads another example's field or builds a record with checks inside it, passed silently before; now `trulic compile` reads it in the row run, where the host builds it and the record's guard runs its checks. One that fails a check is `TRULIC2173` at the example or the seed, whether or not a row reads it, and one that throws anything else, such as an overflow, is `TRULIC3020`. A generic owner's seed has no `Initial` to read, so the landing gate proves the record's checks over the values it sets (`init { Total: Start(2) }`), and a seed Z3 cannot prove is `TRULIC3020`. `dotnet build` stays analysis-only. A generic record with both examples and checks emitted the coverage exclusion on both parts of its companion class and failed to compile (CS0579); it now compiles. §3.3, §8. **Breaking (host API):** an example is now a static property built on its first read and kept (`public static Account Good => …`), not a `static readonly` field, so an example that fails its checks throws at its own read and no longer takes its type's other examples down with a `TypeInitializationException`. Source that reads `Account.Good` is unchanged; a compiled host that bound the field must be rebuilt, and reflection that read it with `GetField` reads it with `GetProperty`.
- **A proof reads a record as passing its checks, and the gate's alarm and mutation analysis cover records (#751).** No path builds a shape or an entity its checks refuse (every literal, `with` and host entry runs them, and an extern's wrapper re-checks a record its host body returns), so the Z3 tier assumes them of a record parameter, a `forall` binding of a record type and a field that holds a record, as it assumes an alias's checks of an alias value: a claim over `a.Limit - a.Balance` with `check Balance <= Limit` is no longer answered with `Account { Balance: 1, Limit: 0 }`. A check the tier does not read gives no fact and refuses nothing. A record's guard that throws at a landing the gate proved raises `TRULIC3021` as an alias's throw does, and a row whose own record input fails its checks is the row's sure failure (`TRULIC2173`). Mutation analysis judges a variant of a shape or an entity with checks by every landing of the type, in its module and its importers, and by its transition arrows' proofs, so a variant whose arrow no longer keeps the record's checks counts as distinguished by analysis. §3.3, §6.9.
- **A transition arrow proves the record it leaves, or checks it itself (#751).** An arrow's update rebuilds the record, so a shape's or an entity's checks hold of the record it leaves too. A check the update or the target can break was an Unverified `vc.invariant` row, "pending implementation"; Z3 now proves it, from the state the arrow starts from (a valid record, so its checks hold), the arrow's `when` and its own `check`s, the earlier arrows' guards in its chain and the types of what it reads. A check the arrow's `when` or one of its own `check`s restates over the updated fields holds without Z3. A command and a fact follow one rule: a record check never refuses an arrow by itself, and an arrow Z3 cannot prove fails the build with `TRULIC3020` at its `with`: `` `Deposit`'s `with { Balance: Balance + amount }` may not be a valid Wallet: Z3 found that for amount = -1, Balance = 0 it fails `Balance >= 0` (Wallet.Overdrawn). ``, with the remedies to guard the arrow with `when`, or to check it on the arrow, `check Balance + amount >= 0 rejects WalletError.<Member>`, against the block's error union. The block's channel stays `TransitionRejection<State, E>`, with one error union per block. A check on fields the arrow does not set is still not read, and a recursive envelope is still refused. §3.6.1. **Breaking:** an arrow whose update can break a record check, and whose guards do not exclude it, no longer builds.
- **A record literal or a `with` lands like an alias value (#751).** A shape's or an entity's checks run wherever a literal or a `with` builds the record, a comparison included, so each is a landing of the body: it counts as raising the rejections its checks name (`TRULIC3002`, `TRULIC3003`), and in a function whose `rejects` clause carries one (`rejects Account.Negative`) a failed check returns it instead of throwing `RecordValidationException`, at a `let`, a `return`, an argument and a field of another record alike. Any other failed check throws as before, and so does one in a lambda, which may run after the function returns; a record a nested path (`with { A.B: v }`) rebuilds is no landing of the body. A record no clause carries owes the gate's proof: Z3 reads each field as the value the literal sets, or, for one a `with` keeps, the base's own, and a record the function is given passes its checks, so they are facts (every construction runs them, a host entry re-checks one it is handed, and an extern's wrapper one its host body returns). A guard that restates a check with the fields read as their values proves it. Where Z3 cannot prove a check, the build fails with `TRULIC3020` at the literal or the `with`: `` `Account { Balance: n, Limit: 10 }` may not be a valid Account: Z3 found that for n = -1 it fails `Balance >= 0` (Account.Negative). ``, with the remedies to guard the fields the failing check reads, to take the record as a parameter, or to declare the rejection. A constant record the build judges owes no proof. **Breaking:** a function that builds a checked record from values it does not guard, and whose clause does not carry the check's rejection, no longer builds.
- **A literal the slot types as an alias lands there (#751).** `[]`, `None`, a list literal and `Some(…)` at an alias over a container take the slot's type, so the typing pass recorded no conversion for them and `[]` and `None` were no landing, though the host built the alias from them and ran its checks. Each is now a landing like any other value, in every position and in each result of an `if` or a `match`: the build judges it where it reads every check, it counts as raising the rejections its checks name, it rejects through a clause that carries one, and otherwise it owes the gate's proof. The build's judge now reads `None` and `Some(…)` under `==` and `!=` and `all` and `any` over a list literal (over no item, `all` holds and `any` does not), so `let p: Positives = [];` needs no proof and `let p: Present = None;` over `check value != None` is `TRULIC2173`. An operand of a comparison (`xs == []`) is still no landing. **Changed verdicts:** a `[]` whose check the build cannot read (a `count`, a call) at a landing no clause carries is `TRULIC3020`, where it built before; a constant `None`, `Some(…)` or list literal that fails its alias's check is `TRULIC2173`. §3.3.
- **A member that takes no argument is a value, spelled in PascalCase (#1249).** `s.Length`, `x.Text`, `xs.Head`, `xs.FirstOrNone`, `xs.Last`, `xs.Reverse`, `xs.Distinct`, `xs.Flatten`, `m.Keys`, `m.Values`, `d.StartOfMonth`, `d.EndOfMonth`, `d.DaysInMonth` and `t.StartOfDay` are written without parentheses, so an expression and a field pattern (`String { Length: 0 }`) spell a member once. A member that takes an argument stays a lowercase call. The old spelling (`xs.head`, `s.length()`) and a value written as a call (`xs.Head()`) are the new error `TRULIC2175`, and `trulic compile fix` rewrites both; a value given an argument keeps the report and gets no fix. A field, a case or an example a declaration names wins over a built-in member of the same name (`x.Head` reads a declared field `Head`, `Kind.Text("a")` builds the case), and a function may be named like a value member: a call that ends in its name calls the function, and `xs.Head()` beside a function `Head` is `TRULIC2175` naming `Head(xs)`. The editor completes a value member as a field, without parentheses. **Changed verdicts:** the proof tier reads `s.Length` of a `String` as a length that is never negative, as it read the parenless `s.length`; the call `s.length()` was refused before. So an alias check over it is read: a landing of an unchecked `String` on `type Code: String check value.Length == 3` is a counterexample (`TRULIC3020`) where it was refused, and a fact such as `s.Length >= 0` proves. A counterexample whose value Z3 holds as an opaque `String` says that Z3 found a value, not Z3's internal name for it. §3.12. **Breaking:** run `trulic compile fix`.
- **A field read through a trait has the trait's field type (#751).** `item.Total` over `item: Billable` is typed by the field `Billable` declares, for every reader of the typed table, not only the landing gate: conformance makes each implementer declare that field with that type (#698), so the value carries the type's checks. A field two visible traits declare with different types stays untyped, and a trait never displaces an aggregate's own field. `LandingGateTests.ALandingTheFactsInScopeDecide_Proves("Doubled")` pins it.
- **The code after an early exit runs under the other side's condition (#751).** After an `if` one side of which always leaves (a `return`, a `reject`, or an `if` both sides of which leave), the shared binder records the rest of the block under the condition of the side that stays, so every rule that reads path conditions reads `if (c) { return …; }` as it reads the same code with an `else`. **Changed verdicts:** a decision table after such an `if` is read under that condition, so a gap or a dead row the condition decides is reported where it was missed, and a gap outside it no longer is; where the decision-table encoder cannot read the condition, the table's reachability is refused, as under an `else` (`ScalarArithmeticPolicy.TemporalResult` now reaches its ordering operators through its table's last row, so its table has no such condition); and a guarded `match` after it is answered by the guard-cover proof, or left to `TRULIC2097`, as under an `else`. The guard-cover proof now declines only a path condition or entry `check` that reads the match's subject or a name its guards read: a condition over other names constrains nothing the proof reads. So `if (stop) { return 2; } return match n { _ when n > 0 => 1, _ when n <= 0 => 0 };` builds in both spellings, where the `else` spelling was `TRULIC2097` before, and `if (n > 5) { … }` still keeps it. `DecisionTableGeneratorTests.TableAfterAnEarlyExit_ReadsTheNegatedGuard_AsAnElseWould`, `GuardedArmExhaustivenessTests.AGuardedMatch_UnderAConditionOverAnotherName_IsLeftToTheProof`, `ModuleVcGeneratorTests.MatchExhaustiveness_UnderAConditionOverAnotherName_IsAnswered_InEitherSpelling` and `BindingWalkConvergenceTests.AnEarlyExit_NarrowsWhatFollows_AsAnElseDoes` pin it.
- **`Alias.Create(value)` returns `Result<Alias, E>` (#751).** `E` is the alias's nested `Rejection` type for inline names, the declared error for checks that name members of one error, or the generated `CreateRejection` union for several owners. The constructor and the implicit conversion still throw `AliasValidationException`, which now carries the typed `Rejection` and ends its message with the check's message. `default(Alias)` stays the one unchecked construction. **Breaking:** host code that read the alias from `Create` reads the `Result`; use the constructor where a throw is wanted.
- **Historical numeric rule, superseded by ADR-0044: The Z3 tier reads an alias's `.Value` with the alias's checks, and refuses `Decimal` arithmetic whose result the host would round (#751).** A claim over `w.Value` no longer sees a value the alias refuses. A `Decimal` `+`, `-` or `*` owes the proof that its exact result is one a `Decimal` holds, at most 28 places in a 96-bit coefficient; where the solver cannot prove it, the claim is refused and the sampler answers it, as for an inexact division. The places alone were the bound before, and `x + 0.0000000000000000000000000001 > x` at `x = 10.0` was proved although the host computes `false`. A sum with zero, a product by one or zero, and arithmetic whose operands' digits fit owe nothing. **Changed verdicts:** a `Decimal` sum or difference over unbounded inputs, such as the example corpus's "addition commutes", is now sampled rather than proved. §3.1.4, §4.8.8.
- **A module is typed once for each set of inputs (#1241).** The analyzers, the rewrites, the emitters and the verification tier each built the typed table of the module they read. Analyses built from the same module, module set, tier and handling forms now share one table, so `trulic compile` on this repository types 419 times instead of 759. A rewrite builds a new tree, which is typed again.
- **A lowercase name in a pattern binds, and a value name starts lowercase (#1241).** `n => n + 1` binds the whole subject at the top of an arm or a `table` cell, `Ready r => Save(r)` binds the value a case matches, and `Full(held)` binds a payload as before. A PascalCase name in a pattern is always a case: one another union declares is `TRULIC2098`, one nothing declares is `TRULIC2100`, and a type's name, or `Some`/`None` over a subject that is no `Option`, is `TRULIC2100` with the advice to write `_` or a lowercase name. A parameter, an entry parameter, a lambda parameter, a `forall` binding or an arm binding spelled in PascalCase is the error `TRULIC2165`, once, at its declaration. The message names the rename (`Status` to `status`, `ProductId` to `productId`); `trulic compile fix` applies it to the declaration and every read the typing pass resolves to it, leaving a type or a case of the same spelling alone, and the editor offers it as a quick fix. An entry parameter of a union's own `transitions` block (#744) is a value name too. A rename that would capture a name already in the declaration is not applied, and of two names with one value spelling (`ID` and `Id`) only the first is renamed; the second keeps its error. The refusals of a bare lowercase arm name (`TRULIC2100` over a subject with no variants, #674, and `TRULIC2002` at its reads, #611) are gone, as is `TRULIC2104` for an entry parameter, whose PascalCase spelling is now `TRULIC2165`. Probes 593, 596, 602, 611, 628, 673, 706, 795, 979, 994, 1032, 1036, 1105, 1108, 1109 and 1123 move: the PascalCase value names are renamed by the fix, the bare arm names now bind, and 979 is refused by `TRULIC2119` at the call it hid (#694). An arm after a top binder is unreachable (`TRULIC2049`), and the warning names the binder rather than calling it a Boolean pair. A PascalCase value beside a Color Color call keeps `TRULIC2130` for the call as well, since a field can still be spelled like its type; `compile fix` leaves a dotted name whose head the type keeps (`Zone.Utc.text` beside `Zone: Zone`) and a verify predicate's subject field as written. [ADR-0040](docs/adr/0040-one-pattern-grammar-read-by-case.md) records the grammar and supersedes the pattern half of ADR-0013 in part. **Breaking:** a PascalCase value name is an error; run `trulic compile fix` to rename it and its reads. A PascalCase name in a payload or a field pattern that the position does not declare as a case (`Some(Red)` over an `Option<Status>`) bound the value before and is now `TRULIC2098` or `TRULIC2100`; write a lowercase name (`Some(r)`). A bare lowercase arm name now binds the subject and closes the match, so an arm after it is unreachable (`TRULIC2049`).

- **`Integer` is the only whole number, and each built-in has one spelling (#1246, ADR-0038).** `Int64`, `Int32` and `Byte` are gone, and `DateTime` is now `LocalDateTime`: the same zoneless label, mapped to `System.DateTime` with `Kind.Unspecified`, with the same literal forms (`LocalDateTime("2026-01-01T09:30")`) and the same boundary parsing. A known foreign spelling in a type position or as a literal constructor head is the new error `TRULIC2159`, whose message names the Trulic type to write: `Int64`, `Int32`, `Byte`, `int`, `long`, `short`, `uint` and `ulong` say "write `Integer`; bound it with a `check` clause", `DateTime` says it names no zone and to write `LocalDateTime`, or `Instant` for a point in time, `Guid` says `Uuid`, `string`, `bool` and `decimal` name `String`, `Boolean` and `Decimal`, and `double` and `float` say there is no floating point (ADR-0007). A module that declares a type or function of one of those names owns it. Every `Integer` slot, field, parameter and return emits `long`; a narrower range is a `check` clause on an alias, and the host adapter casts where a host API needs an `int` (`type WireId: Integer check value >= 0 && value <= 2147483647`, then `repo.Find((int)id.Value)`). The width rules are gone with the widths: `TRULIC2115` keeps the scalar-kind cases and the `Decimal`-to-`Integer` narrowing, `TRULIC2142` refuses a whole-number constant past the 64-bit range, naming `Decimal`, and an element of a `Bytes` literal that is not a constant in 0..255 (`[256]`, or `[n]` over a parameter, at a `Bytes` slot; both failed in the generated C# before), and `TRULIC2054` reads one range. `Bytes.get` gives an `Option<Integer>` in 0..255, and `Bytes.contains` takes an `Integer`. Mixed-width arithmetic typed by its left operand (#1120) cannot occur any more. **Breaking:** rename `DateTime` to `LocalDateTime` (`trulic compile fix` does it, and declines in a system that declares the name itself), and replace each width with `Integer`, stating the bound with a `check` clause where the domain has one; a host value that was an `int` or a `byte` is a `long` now. In C# the generated `Option<Integer>` that `Bytes.get` gives is an `Option<long>`.

- **`trulic init` leaves `docs/generated` out of git, and its `trulic.json` is the schema link alone (#922).** The `.gitignore` it writes or extends lists `docs/generated/`, which every build renders. The starter `trulic.json` holds only `$schema`, so a new project keeps every default, four-space indentation among them; the starter module is written in that format.
- **CI gates on one `trulic` job (#922).** It runs `trulic compile fix --check`, a cold `trulic compile --update-baseline` with its coverage report, then `git diff --exit-code docs/generated mutation-baseline.json`, and skips drafts like the rest of CI. The diff fails a PR that changes a declaration's logic or rows without committing a new mutation baseline, which every later build would otherwise mutate again. It replaces `docs-drift.yml` and the CLI steps inside the `suites` job, and the `test` gate waits on it. `release.yml` runs the same job before it drafts a release, and attaches the rendered page as `trulic-docs-<tag>.html`. The repository renders all three docs formats and commits them.
- **Breaking: `never` and `never ever` replace `forbidden` (#744).** `never A => B` claims that no arrow goes from `A` to `B` (`TRULIC2020` when one does); `never ever A => B` claims that no route does, and `TRULIC2026` is now an error that prints the route. A `never` claim that holds while a route exists gets the hint `TRULIC2162`. Both take a source list and a `because`; neither takes a guard or a payload pattern. The block form is gone. `trulic compile fix` rewrites `forbidden`, in both its forms, to one `never` line per claim, and until it runs analysis reports it as `TRULIC2160`. A comment after a claim stays on its `never` line. `trulic compile fix --check` now exits 1 when it must skip a file whose formatting would drop a comment, and a plain run that skips one counts it instead of printing "Nothing to fix".
- **Breaking: a transition refuses with its block's own `NotAllowed` (#744).** A generated entry returns `Result<Self, TransitionRejection<State, E>>`: `NotAllowed(State, Command)` when the transition lists no arrow from the state, `Rejected(E)` for a `check … rejects`. `E` is the author's `error` union with nothing added, or `NoRejection` for a block that rejects nothing. The injected `InvalidState` member and the synthesized `InvalidStateError` type are gone, so an exhaustive `match` over an author's union no longer covers a member only a transition produced. A host reads `result.Error.IsNotAllowed` or `result.Error.RejectedError`. A verify row writes `rejects NotAllowed`, and the docs read "`Ship` is not allowed while `Draft`". `trulic compile fix` rewrites a row that named `InvalidState`; `TRULIC2057` is retired.
- **Breaking: a fact's head `Captured(c)` is a positional pattern (#744, #1241 D16).** It bound the whole value before a head was a pattern. Where the positional reading fails or means something else (a type case, which has no positional pattern and is bound whole or by its fields; a case with no payload field or with several; a case of one field whose arrows read `c.Field`), the head is `TRULIC2160`, analysis reads it as `Captured c`, and `trulic compile fix` rewrites it to that spelling. A head of one payload field whose arrows read the name as a value of that field's type now binds that field.
- **Breaking: no `Name()` and no empty `with { }` in a transitions block (#744).** A transition with no parameters is `Ship: Paid => Shipped`. `trulic compile fix` drops the parentheses and the empty clause, and rewrites a block of one arrow to the one-line form; until it runs, analysis reports each as `TRULIC2160`.
- **Terminal states are inferred, and the dead-end heuristic is retired (#744, #936).** `TRULIC2022` is gone. With an `init`, `TRULIC2021` reports a state no route from it enters.
- **The transition diagram is a Mermaid flowchart (#790).** A `never` edge is red and dashed through `linkStyle`, which the state-diagram grammar read as three states that do not exist, and a state no arrow names is declared by a bare id, which the state-diagram `state Name` form did not register. `docs.json` renames the claims array to `never` and gives each claim `ever`.
- **A universal claim is one block: `verify "label" forall (…) { … }` (#922).** Z3 answers the claim first. When Z3 refuses it (`TRULIC3006`), the sampler answers it, and the refusal still warns. Each claim carries one badge: `proven`, `sampled(N)`, `failed` or `refused` (`TRULIC3008`, when the sampler cannot answer either). A `verify` block without `forall` keeps `verified` and `failed`. `forall` is allowed only on a function's `verify` block. Contract obligations read only blocks without `forall`, and a `rejects` row inside `forall` is a parse error. The mutation step of `trulic compile` judges variants with proven and sampled claims alike, and a proven claim that Z3 no longer proves counts as a flip. The CodeLens, both doc emitters and the VS Code grammar show the badge. Entry names read `forall_{Function}_{label}`. Schemas: verification-result 0.6 carries the sampled case count, and doc-artifact 0.21 lists `forallClaims`. **Breaking:** the `proof` and `conjecture` keywords are removed, and either one is a parse error whose hint names the new spelling; rename `proof "x" forall` and `conjecture "x" forall` to `verify "x" forall`. Verify labels that name the same entry are now error `TRULIC2156`, because each label names one verification entry: the same label twice on one declaration (a function, with or without `forall`; a type alias; a shape's or entity's transitions; a projection), or labels that differ only in what the entry name drops, such as `a-b` and `a b` on two `forall` claims. Rename one of them, for example `verify "bounds"` and `verify "bounds rejects"`; the message names both labels. Before, a `proof` and a `conjecture` could share a label, two alias blocks with one label ran as two rows under one name, and two `forall` labels that named one entry crashed `compile mutate --with-proofs`. A claim that Z3 refused and that a `proof` reported as `refused` is now sampled: it reports `verified` with a `sampled(N)` badge, or `failed` with the counter-example. A `conjecture` that read an enclosing parameter it did not quantify was `unverified`; the sampler now draws that parameter.
- **Historical numeric rule, superseded by ADR-0044: `rounded` stands on its own (#749).** `chosen rounded HalfEven to 2`
  rounds a value without a division, and `share * 100.0 rounded HalfEven to 1`
  rounds the product. `a / b rounded …` keeps its meaning: it rounds the
  quotient. Three spellings are now compile errors: a `rounded` term beside
  `+` or `-` (`TRULIC1012`, parenthesise the part you round), a rounded
  division by a literal `1` (`TRULIC1013`, round the value directly), and a
  rounding over a whole number that changes nothing, `to N` or a `by` step
  that divides 1 (`TRULIC2155`). `headcount rounded HalfUp by 10` is legal and
  typed `Integer`. A `proof` refuses every standalone `rounded`; the exact
  `n / k rounded Floor to 0` still discharges. An unannotated `let` over a
  rounded value or a `/` now has a type: an `Integer` for a rounded whole
  result, a `Decimal` otherwise. `let half = n / 2; return half;` at an
  `Integer` return is now `TRULIC2115`, where the C# compiler refused it
  before; a `let` that must stay an `Int32` takes an annotation. A rounded
  value and a quotient have that type where they stand too, so a list, an
  option, a callback result and a `fold` accumulator built from one have a
  type. `let xs = [d rounded HalfUp to 0]; return xs.map(x => x rounded
  HalfUp by 10);` at a `List<Integer>` return now compiles, and
  `[1].fold(0, acc => z => acc + n / 4)` at an `Integer` return is now
  `TRULIC2115`; the C# compiler refused both before. A number compared with a
  rounded value or a quotient is still compared as a number. A whole rounded
  result takes the width of the slot it fills, not of the function's return,
  so a list of whole rounded results in a function that returns an `Int32` is
  a `List<Integer>`, and the step of a `fold` or `reduce` that accumulates an
  `Int32` compiles at any argument.
- **A host constructor and `with` run a constrained alias's checks (#974).** `new Money(-1m)` and `money with { Value = -1m }` in host C# throw the same `AliasValidationException` as the conversion `(Money)(-1m)`; before, both built an invalid `Money`. The generated alias is no longer a positional record struct: it declares `Value` with a checking `init`, the public constructor, and `Deconstruct`, so valid host code compiles as before. `Create`, `Parse` and the conversion check once, as before. `default(Money)` and `new Money()` run no code and hold the base type's default value; §3.3 states this one exception, and `ConstrainedAlias_Default_HoldsTheBaseDefaultForEveryBaseType` pins it for every base type. A check of an alias over `Instant` reads the stored UTC value in `Create` and the conversion as well, as `Validate` already did; before, a `+02:00` input could fail a check that `Validate` passed.
- **Two `Option` values order (#1148).** `<`, `<=`, `>` and `>=` over two
  `Option` values of one payload type that orders are defined: `None` is below
  every `Some`, and two `Some` values order by their payloads, also through
  nested `Option` types. `Some(5)` and `None` take the type of the other
  operand when their constant fits its payload. An `Option` of a payload that
  does not order (`Bytes`, `Boolean`, a shape), two `Option` values of
  different payload types, an `Option` beside a scalar, a constant that does
  not fit (`o < Some(1.5)`), and an ordering with no payload type
  (`None < None`) are `TRULIC2126`, which names the reason. A verify row that
  orders an `Option` result follows the same rule. The `proof` tier
  refuses an `Option` ordering (`TRULIC3006`). §3.10 states the rule.
- **An `Option` of one number fills an `Option` slot of another (#1147).** At
  a `let`, a `return`, a call argument, a `verify` row input, a field, an
  `example`, a `with` update, each branch of an `if` or a `match`, and each
  element of a list literal, an
  `Option<Integer>` or `Option<Int64>` fills an `Option<Int32>` slot: the
  payload narrows at run time, and a value out of the `Int32` range fails as an
  overflow does. `None` passes unchanged, and a widening such as
  `Option<Int32>` at an `Option<Integer>` slot converts too. A `Decimal`
  payload at a whole-number payload slot is `TRULIC2115`, because the
  conversion would drop its fraction, and so is a constant that does not spell
  its payload (`Some(1.5)`). A constant in an `==` operand or in a `verify`
  row expectation is not judged yet (#1168). §3.1 states the rule.
- **A bare variant in a payload names the variant (#1134).** A bare name at a payload position whose type declares it as a variant is that variant, as a bare name at the top of an arm is. The positions are a `Some(…)` payload, a variant payload and the field of a shape destructure, at any depth. `Some(Online)` over an `Option<Status>` matches `Status.Online`; it was a binding that matched every `Some`, so a second arm was unreachable (CS8510). Any other bare name in a payload still binds, for example `Some(x)`, or `Some(Red)` over an `Option<Status>` when `Red` is a variant of another union. **Breaking:** `S(Draft)` in a variant payload and `Holder { St: Draft }` in a shape destructure bound the payload before, and now name the variant; so does `Some(Draft)`. An arm that read such a binding now reads the variant. Rename the binding, for example `Some(d) => Rank(d)`.
- **A callback over a `String` or a `Map` receives a typed element (#1103).** A callback over a `String` receives each code point as a one-code-point `String`, and a callback over a `Map<K, V>` receives an entry with the fields `Key` and `Value`. A member on the element is judged as on any value of its type: `s.any(c => c == "a")` and `m.any(kv => kv.Key.length > 1)` compile and run, and `s.any(c => c.keys.length > 0)` is `TRULIC2122`. A walk that gives elements back is typed too: over a `Map`, `filter`, `sort`, `take` and `drop` give a `List` of entries, `min` and `max` an `Option` of an entry, and `reduce` an entry. No declaration can write the entry type (#1126); §3.12 states the surface. A module that declares or imports its own `Entry` keeps the built-in entry in its walks. A user function can be called on the element (`c.IsA()`), and arithmetic over an entry or a built-in container (`List`, `Option`, `Map`, `Result`), a negation included, is `TRULIC2117`. A match inside a `Some(x)` arm names the variants of the payload's union, bare or qualified, so `Some(x) => match x { Idle => … }` over an `Option<Sig>` compiles (#881, in part; an alias over `Option<T>` stays open). `sort` with a collation now takes a `Map` with a `String` selector. **Breaking:** a variant arm over a `Map` callback parameter is `TRULIC2100` instead of `TRULIC2124`; match `kv.Value`. A count, a fold or another walk over a `String` counts a surrogate pair once, as `length` does. The result of `count`, `sum` and `fold` over a `String` or a `Map` is judged at its slot, so `s.count(p)` at an `Int32` slot is `TRULIC2115`, an entry as a `sort`, `min` or `max` key is `TRULIC2125`, and `kv + kv`, `-xs` or `xs.take(1) + xs.drop(1)` is `TRULIC2117`; each failed in the generated C#, at run time or as an undischarged proof before.
- **An intrinsic argument of the wrong type is refused (`TRULIC2132`, #1082); a `Map` takes no `contains` (#1099).** The dogfooded intrinsic policy states each member's argument types per receiver kind, and `s.contains(1)`, `m.get(0)` over a `Map<String, Integer>` and `at.add(1)` over an `Instant` get `TRULIC2132` instead of a host error. The argument mismatches of `startsWith`, `endsWith`, `slice` and `remove` move from `TRULIC2120` to `TRULIC2132`. An integer literal takes the type of its slot, so `xs.add(1)` over a `List<Int32>` stays legal. A call with another argument count than the policy states, such as `s.contains("a", "b")`, is `TRULIC2120` instead of a host error. **Breaking:** `m.contains(x)` over a `Map` is `TRULIC2122`; test a key with `containsKey`.
- **`TRULIC2122` refuses ten sequence members on a `String` and a `Map` (#1098).** On a `String`: `head`, `firstOrNone`, `filter`, `sort`, `map`, `min` and `max`. On a `Map`: `head`, `firstOrNone` and `reverse`. Each gave a character, an entry or a host sequence of them, which no Trulic type names, so the member after one reached the host. The other walks on those receivers gave or handed host values; #1103 supersedes that, and they now give and hand a typed element. **Breaking:** on a `Map`, read `keys` or `values`; on a `String`, use `take`, `drop`, `slice` or `length`, or take a `List<String>` parameter. The binder gives the call forms `text()`, `toLower(l)` and `toUpper(l)` a `String` result, so the rule refuses these members after them too, and `slice` and `startsWith` after them now lower. Over a `List`, `head` and `firstOrNone` now give an `Option` of the element, and the member after one is judged (#1081).
- **A count is an `Integer` everywhere (`TRULIC2115`, #1083).** `length` lowered to a C# `int`, so `xs.map(s => s.length)` as a `List<Integer>` did not compile, and a count at an `Int32` slot compiled by accident. `length` now lowers to the C# type of `Integer`. **Breaking:** `s.length`, `xs.length()`, `xs.count(p)` and `s.length + 1` at an `Int32` slot (a return, an argument or a payload) get `TRULIC2115`; declare the slot `Integer`. `xs.count(p)` there failed in the generated C# before. A `fold` accumulates at the type the binder gives it: an integer-literal seed takes the slot the fold fills, and with no slot it is an `Integer` (or a `Decimal` when the callback gives one), so an `Int32` fold into an `Int32` slot still compiles and a seed past the `Int32` range no longer narrows.
- **`take`, `drop` and `reverse` over a `String` give a `String` (#1084).** They gave a host sequence of characters, so `s.take(1)` as a `String` did not compile. They now count in code points, as `length` does.
- **A call on a Color Color value with two readings is refused (`TRULIC2130`, #1088).** `Bytes.FromHex("00ff")` over `Bytes: Bytes` called a visible `FromHex(b: Bytes, s: String)` without a diagnostic. A call that both a static member of the value's type and a function taking the value first answer now gets `TRULIC2130`. **Breaking:** write `FromHex(Bytes, "00ff")` for the function, or rename the value.
- **`compile verify` discharges proofs, conjectures and module VCs on a bounded SMT pool (#1014).** The CLI defaults to the available processor count; `verify.maxParallelSmt` overrides it. The LSP keeps its conservative default; see [ADR-0004](docs/adr/0004-live-verification-lsp-integration.md#worker-pool--min8-processorcount---1-configurable-single-pool). Cache reads and write-back stay on the coordinating thread. Verdicts, states and result order stay the same; see `Examples_Corpus_ParallelDischarge_MatchesSequential_OrderAndVerdicts`.
- **`compile mutate` accepts `--max-parallel <N>` (#1014).** The runner already bounded variant work by `ProcessorCount` with no CLI knob. The new option pins the bound; result order does not change. The default stays `ProcessorCount`.
- **The member surface is closed (`TRULIC2123`, #739).** Member access now
  resolves only declared Trulic fields, intrinsics, and Trulic functions.
  Unknown host properties no longer pass through to generated C#. Unknown
  calls keep `TRULIC2002`; aliases, `.Value`, and the supported temporal API
  remain available. **Breaking:** replace host member access with a declared
  Trulic operation.
- **`compile verify --fail-on` adds to the default failing set; `--fail-on-only`
  replaces it.** The option built the set from its tokens alone, so
  `--fail-on refused` — a request for a stricter gate — dropped `failed` and
  `unverified` and exited 0 on a tree with a failing row. `--fail-on <states>`
  now adds the named states to the default set `failed,unverified`, and the new
  `--fail-on-only <states>` replaces it, which keeps "failed but not unverified"
  expressible. `--fail-on-only none` is the explicit empty set; `--fail-on none`
  is an error, because a token that empties the set contradicts a flag that
  adds to it. The two flags together are an error. **Breaking:** a job that used
  `--fail-on` to narrow the set moves to `--fail-on-only`.
- **Both `compile verify` verdicts name the states they left out.** A `failed`
  or `unverified` row outside the failing set printed a bare
  `All verifications passed.`, which is the green line over a red row this
  release exists to remove. Each verdict now carries the counts, as
  `All verifications passed (1 failed excluded by --fail-on-only — see the rows
  above).` and `Verification failed (1 unverified excluded by --fail-on-only —
  see the rows above).`, so a run that holds both a selected failure and an
  excluded state reports both.
- **The gate commands refuse an empty input tree.** `compile verify`,
  `compile check` and `compile format --check` exited 0 when the directory held
  no `.trulic` file, so a renamed or emptied domain directory read as a green
  gate — the state the scaffolded `trulic-verify.yml` gates on. Each now exits 1
  and the message names the directory. `compile mutate` joins them, in place of
  the baseline's "carries no modules" refusal (exit 2), which read like a red
  baseline rather than an empty one. Pass the new `--allow-empty` where a tree
  legitimately holds no module: `compile verify` then runs on and writes an
  empty `--logger` and `--coverage` report, and `compile mutate` ends the run.
  `compile format` in place and `--stdout` are not gates and keep their notice.
  **Breaking:** a pipeline that points a gate at a tree that may be empty adds
  `--allow-empty`. `--allow-empty` reports an empty run rather than no run:
  `--logger` writes a suite of zero tests, which a publisher reads as passing,
  and `--coverage` writes a zero-line report at a 100% rate. The help text,
  `docs/getting-started.md` and `docs/coverage.md` state that reading.
- **`compile mutate` reports what the run lost, and every output reads it.**
  The gate counted indistinguishable variants only, so a variant lost to the
  harness (`Unassessed`) — a codegen regression that breaks every variant's
  manifest — produced zero findings and exit 0. The run's loss is now one
  `MutationLoss` value (`NoLoss`, `VariantsLost`, `NothingAssessed`,
  `NothingDerived`) that the console line, the `--format json` artifact, the
  `--write-baseline` decision and the exit code all read, so no two outputs can
  answer differently. With `--fail-on` or `--fail-on-new` selected,
  `VariantsLost` and `NothingAssessed` exit 4 when the run found nothing else; a
  real finding outranks a loss and keeps exit 3, exit 4 is distinct from the
  refused baseline (2), and a run that derived no variant exits 0 while still
  saying so. A denominator emptied only by analysis-rejected or
  proved-equivalent variants is no loss, because those carry evidence.
  `--write-baseline` declines on any loss whichever gate the run selected —
  including none, which is the invocation that creates a baseline — because a
  ratchet's stored side records what a measurement accounted for, and it is
  refused outright alongside `--target` (exit 2), since a scoped run would file
  whole-tree hashes off one declaration's measurement. The
  denominator ratio line prints unless the run derived nothing, `0/0` included.
  **Breaking:** the `--format json` artifact is schema `0.2`, adding the
  required `UnassessedCount`, `NoIndependentOracleCount` and `Loss` fields.
- **`compile verify --logger` writes its file when the run aborts.** An abort on
  config, analysis or host-compile errors, and the new empty-tree refusal,
  returned before the TRX or JUnit file was written, so a CI publisher saw no
  suite rather than a failing one. Every abort that is a property of the
  workspace now writes the requested artifact with one `unverified` entry —
  nothing was attempted, so nothing was false — which names the offending file
  and carries the aborting diagnostics. Both exporters still count that entry as
  a failure, so the suite fails. A `--input` directory that does not exist takes
  the same path as the emptied one, because a rename is the other half of the
  same accident. An invalid command line stays the exception, and now on every
  path: option validation runs before the missing-directory abort, which used
  to write an artifact for a run whose flags were never checked. A diagnostic
  that carries no source position no longer renders as `(0,0)` in either
  console renderer or in the artifact: `DiagnosticOutput.Position` answers where
  anything points, for diagnostics and for rendered rows alike. The abort entry
  points at its first offending diagnostic — the analysis abort at the offending
  source, the config abort at the position `TRULIC4001` names — and at the file
  alone when the cause has no position: a TRX `Description` and a JUnit `line`
  attribute name a position only when one is known, rather than defaulting to
  `(1,1)`, a line the abort has nothing to do with.
- **`compile verify` names a run that evaluated no row.** A tree whose
  declarations carry no verification passes the empty-tree gate, evaluates
  nothing, and printed `All verifications passed.` over a `--logger` suite of
  zero tests and a coverage report at a 100% line rate — the same unmeasured
  green as an empty directory, one layer in. The verdict now reads
  `All verifications passed (0 rows evaluated — no declaration in this tree
  carries a verification, so a passing suite is not evidence).`, and the TRX
  and JUnit artifacts carry the same sentence beside their zero counters. The
  exit code is unchanged: such a tree is legal, and what was missing was the
  name for it. `docs/coverage.md` states how to read a report with
  `lines-valid="0"`.

- **`Bytes` is an immutable value type ([ADR-0033](docs/adr/0033-bytes-is-an-immutable-value-type.md)).**
  `Bytes` lowered to a bare `byte[]`, so a host array reached the domain by
  reference: a write to it after construction changed a shape's `Equals` and
  `GetHashCode`, a `with` clone shared it, and a function returning its
  parameter handed the caller its own array back. It now lowers to
  `Trulic.Runtime.TrulicBytes`, which copies every array that crosses in and
  hands back only read-only views (`AsSpan()`, `Memory`) or fresh copies
  (`ToArray()`). There is no conversion to or from `byte[]`, and no runtime
  length cap — bound one with an alias `check`. **Breaking:** a host
  constructing a generated type passes `TrulicBytes.From(array)`, and an
  extern implementation takes and returns `TrulicBytes`.
- **An extern implementation can no longer mutate its input.** The purity gate
  bans ambient reads, `unsafe` and mutable statics, and never checked argument
  mutation: `data[0] = 0`, `Array.Reverse(data)` and `Array.Clear(…)` all
  passed with zero diagnostics. The value type closes both directions, so each
  of those bodies is now a compile error.
- **`Bytes.FromString` refuses a string UTF-8 cannot represent.** The shared
  lenient encoder replaced an unpaired surrogate with U+FFFD, so
  `Bytes.FromString("\uD800")` answered the bytes of a string the author did
  not write and reported nothing. The argument is a literal, so **TRULIC2042**
  now refuses it at `compile check` and names the offending position, as it
  already did for `Bytes.FromHex("zz")`. At run time the same string is a
  defect and throws, because the conversion has no rejection channel — the
  rule `Standard.Encoding.ToUtf8` already followed for the same conversion.
- **The host-facing result types hand out read-only collections.**
  `DomainOutcome.Intents`, the errors of a failed `ParseResult`, and the error
  list of a failed `ValidationResult` each exposed the array or list behind
  them, so a host cast the property back and wrote to a value it had already
  received. Each one now snapshots into a read-only collection at
  construction, and `ZoneDatabase.Ids` — one process-wide listing behind a
  `Lazy` — does the same. `README.md` states the rule: a value never changes
  after it exists.
- **`Standard.Security` returns fixed-length aliases.** `Sha256`, `Sha512`,
  `HmacSha256`, `HmacSha512`, `Md5` and `Sha1` return the aliases the new
  `Standard.Digests` module declares, each with one `check` on the byte count.
  Parameters stay `Bytes`.
- **A verify row whose expectation a ONE-HOP alias refuses compares the raw
  value instead of throwing.** The manifest lifts a row's expectation into the
  alias the function returns, and that lift runs the alias's checking
  conversion. A row such as `verify "wrong" { () == "" }` over
  `type Name: String check value.length > 0` therefore threw while it built its
  expected value and reported "could not run", where the release before it
  reported `Failed` with `expected  / actual x`. The row now falls back to the
  comparison it made before the lift existed, so the OPERATOR decides: `==`
  reports the mismatch with the raw expected and actual, `!=` passes, and an
  ordering answers over the values. Three expectation positions take the rule:
  a row's own expectation, a field inside an `is { … }` pattern, and an `emits`
  event's field. The fallback covers the one statement that writes the lift and
  everything it can raise — the alias's refusal, and a `check` that divides by
  the expected value or overflows on it. It covers no other statement: a row
  that throws elsewhere, its own call included, reports `Unverified`. It also
  reaches only the conversion the manifest writes, so a longer alias chain and
  a construct expectation's alias-typed field still report `Unverified`, as
  they did before this change
  (`probes/961-construct-expectation-alias-field`).

### Added

- **First-class `enum` declarations (#353).** `enum Channel { Web, Store = 5, Phone as "call_center" }` declares a closed set of constants with no payloads. A member takes an optional `= <integer>` host discriminant, a non-negative integer no larger than `2147483647` (C# numbering otherwise: the first member is `0`, each next one is the previous plus one; a value above the bound, written or implied, is `TRULIC2137`) and an optional `as "<alias>"` wire string. An enum compiles to a C# `enum` plus a `<Name>Boundary` companion whose `Parse`/`ParseDraft` accept the member name, its alias or its declared integer and reject anything else with the new parse code `UnknownEnumValue`, which carries `availableValues` (names and aliases) in `Meta`; `.text` renders the alias where one is declared. `match` over an enum is exhaustive like a union's. A member with a payload is `TRULIC1011`; a duplicate member, discriminant or alias (or an empty alias) is `TRULIC2134`–`TRULIC2136`, a member applied as a call or a record is `TRULIC2138`, and a member named after its enum is `TRULIC2061`. Enums appear in generated Markdown (an `Enums` section) and JSON docs (doc-artifact schema 0.18, a required `enums` array; parse-result schema 0.5), in the LSP outline, hover and completion, in the formatter and the VS Code grammar. Enums are not orderable, and a `transitions` block still keys on a union-typed status field.

- **A convergence gate over the analyzers, derived from emitter IL
  (`CoLoweredKindConvergenceTests`, #1045).** The gate reads the shipped
  assembly and derives the CO-LOWERED KIND CLASSES — the node kinds one dispatch
  method's cases reach one witness through, where a witness is a helper whose
  signature admits an `AstNode`. It crosses those classes against the node kinds
  each analyzer type-tests, and fails when an analyzer classifies some members
  of a class and not the rest. Nothing lists a node kind, so a kind joins a
  class the day an emitter lowers it. Six classes and 43 crossings hold today,
  baselined against #690, #970 and #1036 and asserted in both directions, so a fix
  must delete its rows. The IL read answers alike in Debug and Release: a Debug
  build spills an `&&` chain into one boolean, and the read threads that merge,
  pinned on hand-built IL. **The claim is a necessary condition on an analyzer's
  coverage and not a sufficient one: measured against the five Phase 2 instance
  defects, the gate is red on none of them**, and a construction and its `with`
  update are not one class because the definition declines to call
  `EmitCoerced`'s re-dispatch a shared case. No analyzer and no emitter changes
  here. What the IL read cannot see is in
  `docs/testing/unfalsifiable-surface-taxonomy.md`.

- **The conjecture sampler's interpreter reads a `match` (#897).** The SMT tier
  gained a `MatchExpr` case, and the sampler did not, so one claim written as
  both a `proof` and a `conjecture` got a green proof and a red conjecture. The
  interpreter now evaluates a `match` first-match over the value kinds it draws:
  a literal pattern and the wildcard, with a `when` guard evaluated after the
  pattern and an arm body that is an expression or a block. A guard and a body
  read the subject by the name its declaration gave it, because Trulic has no
  arm-local binding pattern. A conjecture whose binding is a union is still refused at the BINDING,
  with the missing generator named (#279) — the sampler draws no union value, so
  a union subject never reaches the match. A pattern form the interpreter does
  not read is `Unverified` with the form named, never a counter-example.

- **`compile mutate` derives a variant from a `match` arm's result
  (`MatchArmResultStep`, #755 gap 3).** The v1 catalog stepped a zero-payload
  union variant only in a decision-table output cell, so a module that writes
  its decisions as `match` arms derived no variant at all and its mutation gate
  exited 0 without asserting anything. An arm whose result is a zero-payload
  variant of an enumerable union now steps to the next declared zero-payload
  variant, cyclically — the same step, at the other construct that writes one
  result per branch. A payload-carrying result, a literal, a call and a name the
  arm pattern binds all decline. The run artifact's schema moves to `0.5`.

- **`TRULIC2122` refuses an intrinsic member the receiver's type does not
  carry (#810, #979).** Every intrinsic name was reserved for every receiver,
  so `m.add(1)` over a `Map` and `xs.at` over a `List` passed `compile check`
  and reached the host as CS1061. `IntrinsicReceivers` now owns the receiver
  axis, composed from the three tables that state it, and the refusal names the
  receiver's type, the member, and what that type does carry: `'add' is not a
  member of 'Map'. 'Map' carries all, any, contains, containsKey, drop, every
  and 18 more (the reference lists them).` A near miss is pointed at, both ways,
  so `xs.containsKey` on a list reaches `contains` and `m.contains` on a map
  reaches `containsKey`. The rule reads the RECEIVER and not the argument, so a
  member the host resolves for one argument shape and not another is admitted
  and the wrong shape stays the host's: a map's ELEMENT is an entry, so
  `m.any(kv => m.contains(kv))` runs and `m.contains(key)` is still CS1929. An alias is judged by the type
  it refines and the message names both — `'keys' is not a member of 'Email', an
  alias over 'String'`. A receiver the binder does not type is not judged, and two
  neighbouring codes keep their cells: a `Bytes` receiver stays `TRULIC2118`,
  and the CALL spelling of a time member stays `TRULIC2111`. Its PARENLESS
  spelling had no owner at all — `xs.at` on a list, and `d.at` on a byte string,
  both passed check and named a host member that does not exist. Both rules now
  subtract that neighbour by SPELLING rather than by name, so `TRULIC2122` takes
  the first and `TRULIC2118` the second. `TRULIC2120` stays the call-contract
  code: arity, argument type, call form and equality on a member the receiver
  carries. No program that compiled before is
  refused. A refused cell the emitter LOWERS is offered to Roslyn with its
  argument list completed from the same table the rule reads, and the host must
  refuse it for the MEMBER's absence rather than for an argument count or an
  argument type — `IntrinsicReceiverGridTests.ARefusedCell_IsAProgramTheHostRefusesToo`
  holds that. The rest of the refused cells are the parenless spelling of an
  argument-taking member, which the emitter writes into C# unchanged, so the
  host's objection there is `#834`'s and `#830`'s rather than this rule's. Those
  cells are baselined against the two, with the mechanism read from the
  invariant sweep's own list, and
  `IntrinsicReceiverGridTests.EveryTemplate_TypesOnAReceiverThatCarriesTheMember`
  fails the day one of them compiles.
  `docs/testing/unfalsifiable-surface-taxonomy.md` records why the answer is a
  baseline and not one more oracle: emit → Roslyn reads the emitter's own output,
  so it certifies the emitter's blind spot along with the table. The sequence
  members bind over a
  `String` and a `Map` through the host's own sequence type, and `add` shifts an
  `Instant`, a `DateTime`, a `Time` and a `Duration` by a `Duration`, so all of
  those stay legal; §3.12 records that a sequence member's result on a `String`
  or a `Map` is a host sequence no Trulic type names. The
  reference's Receiver column is generated from the table, so §3.12 can no
  longer document a member a receiver does not have; §3.9 said a map does not
  carry `contains` and now says what it does carry it FOR, and a `Map` carries
  no `add` at all (it inserts with `set`).
- **String, List, and Map values have seven new intrinsic operations.**
  `String.startsWith` and `String.endsWith` compare ordinal code points.
  `String.slice(start, count)` clamps both bounds and counts Unicode code
  points. `List.last` returns an `Option`. `List.distinct()` keeps the first
  value under declared equality. `List.flatten` removes one list level.
  `Map.remove(key)` returns a new map and accepts an absent key. The binder
  reports `TRULIC2120` when a receiver, argument, call form, or equality
  contract is invalid. Mutation analysis now perturbs each operation. The
  mutation-run artifact schema is `0.3` because its operation enum adds
  `IntrinsicCallReplacement`.
- **`TRULIC2119` refuses a call whose `contextual` callee needs a capability the
  caller does not hold.** A capability is a parameter, so a call must supply it,
  and only the caller's own `using [...]` clause can. A `pure` caller holds
  none, and a `contextual` caller holds exactly what it declares; both left the
  emitter nothing to thread, so the call reached Roslyn as `CS7036` with
  `compile check` clean (#655's last paragraph, #657). One code covers both,
  because both ask whether the caller's capability set covers the callee's. The
  message names the caller, the callee and every capability the caller cannot
  supply, and the `help:` line names the remedy. The rule reads one relation, so
  the bare, qualified and member-call spellings are one call site, and a
  `contextual` callee that declares no capability stays callable from anywhere.
  An `extern` caller holds none either, and takes its own remedy: an `extern`
  cannot declare a capability without ceasing to be host-implemented (ADR-0005).
  A pattern head is a binder, so a variant that shares a callee's name stays
  legal, and a member spelling is read by the bare name the emitted call binds.
  The caller is the declaration that CONTAINS the call: a `shape` and a
  function may share a name, and the shape's `check` keeps the shape's scope.
  `docs/language-reference.md` §4.4 states the rule and where it stops.
  **Breaking:** a program that wrote such a call no longer passes
  `compile check` — it did not emit before either.
- **`TRULIC2118` refuses an intrinsic a `Bytes` receiver does not carry.** A
  byte string answers `length`, `get`, `contains`, `take`, `drop` and
  `reverse`, and the three truncations give a `Bytes` back. `map`, `fold`,
  `add`, `head` and the rest are refused on a receiver the binder types — a
  parameter, an alias chain, a field read in its own shape's `check`, and a
  `let`, a field hop or a call result over one; a receiver it cannot type
  draws nothing and reaches the host (#810). `.reverse` and `.take` previously
  lowered to `TrulicList.From(…)` and reached Roslyn as CS0029 on a program
  `compile check` accepted. The rule also refuses a carried member spelled at
  an arity it does not take, in either spelling — `d.take(1, 2)` and a
  parenless `d.take` both report it, and a name a byte string does not carry
  is refused in either spelling too. Each member that takes an argument takes
  an `Integer`, so a wider number is refused where it stands rather than
  reaching the host. The temporal rule reads a CALL, so a time member CALLED on
  a byte string stays `TRULIC2111`, which names the types the member does live
  on; the parenless spelling is this rule's, and reports `TRULIC2118`. An alias
  over `Bytes` carries the same members at any chain depth.

### Fixed

- **A nested destructuring sub-pattern names a variant of its field's type (#627, #618).** `Holds { Slot: Box { X: r } }` passed `compile check` and then failed Roslyn with `CS0246`, because only the outermost pattern was qualified, against the match subject's union. The rewriter now qualifies each sub-pattern against the declared type of the payload field it sits in, at any depth, in a `match` arm and a `table` row, inside `Some(…)`, and for a payload union the consumer does not import. The positional spelling `Holds(Box(r))` takes the same route, so it no longer fails when a second visible union declares `Box`. A bare name in a field position still binds. An inner `match` over a payload binding (#618) is pinned for both spellings, both binder depths and both sites; see `NestedSubPatternQualificationE2ETests` and `NestedArmPayloadMatchE2ETests`.
- **A named-record pattern and a `table` row carry their payload field's taint.** `Data { Value: v }` bound nothing in the taint analysis, and no `table` row pattern bound anything, so `v` carried no tag and `Publick { Value: v }` over an `@PII` field passed without `TRULIC2023`. Only the positional spelling in a `match` arm reported it. Both spellings now bind the same payload position by field, at any depth, in a `match` arm and in a `table` row; see `PatternBinding_OfATaggedPayloadField_Produces_TRULIC2023`.
- **A transition keeps the static reading of a Color Color variant (#633).** Over a field `Phase: Phase`, `check Phase == Phase.Open` and `Mark.Tagged(n)` passed `compile check` and then failed Roslyn with `CS0176`, because the transition rewrite rooted every dotted path whose head is a field on `self`. The rewrite now asks the binder's Color Color rule, as the emitter does. `TransitionFieldPathTests` runs each spelling of a field reference in each expression slot of a transition arrow.
- **An alias cycle is refused (`TRULIC2127`, #968).** `type A: B` with `type B: A`, or `type A: A`, passed `compile check` and then failed Roslyn; a three-alias cycle overflowed the compiler's stack in `compile emit`. Analysis now reports each alias on the cycle and names the cycle (`A → B → C → A`).
- **A duplicate alias declaration is reported instead of crashing `compile check` (#968).** Two `type B: …` declarations in one module stopped analysis with "An item with the same key has already been added". TRULIC2003 now reports the second declaration.
- Sampled counterexamples use invariant numeric text on every locale.
- LSP hover Markdown uses LF line endings on every host.

- **A transition target's payload is checked, and it lowers (#979).**
  `Draft => Cancelled(reasn)` passed `compile check` and reached the host
  compiler as a raw CS0103. Two owners walked an arrow's guards and its `with`
  updates and skipped the target: `UndefinedReferenceAnalyzer`, so a name that
  resolved to nothing was never reported, and `UfcsRewriter`, so a name that DID
  resolve emitted verbatim — `Cancelled(Note)` over a host field, and
  `Cancelled(Describe(reason))` over a module function, both CS0103.
  `Binding.CodeRootEnumerator` already roots the payload as executable code.
  Both owners now read it. An argument that names nothing is **TRULIC2002** at
  the argument — the same error the name gets in any other position — and an
  argument that names a field, a capability or a parameter, or that calls a
  function the module binds, lowers and runs. The target's NAME stays the state owner's: **TRULIC2006** and
  **TRULIC2066** answer for it, so one typo is not reported twice.
- **`self.<field>` is a legal read in a transition arrow, and `self` alone is
  not a value.** The emitted entry method takes the host as a parameter named
  `self`, so the written-out receiver lowers wherever the bare field does. The
  arrow scope carried the bare names only, which refused the explicit spelling
  in a guard and in a `with` update with **TRULIC2002**. What may follow the dot
  is a question about the HOST TYPE, and #658 settled it: a name resolves on a
  receiver when it is one of the receiver's fields, or a function the emitted
  form accepts there — lowered to `F(receiver, …)`, or reached through a trait
  the receiver implements. `UfcsRewriter.MembersResolvingOn` is that answer, and
  the analyzer KEEPS it rather than rewriting `self.X` to a bare `X` for the
  arrow's scope to resolve a second time. `self.Summarize()` over
  `pure Summarize(o: Order)` and `self.Shout()` over `pure Shout(n: Named)` are
  therefore calls the arrow makes; `self.<parameter>`, `self.<capability>` and
  `self.<unknown>` are refused, each with a reason of its own and reported at the
  MEMBER rather than at `self`, which is the token the author wrote correctly.
  `SelfReceiverMemberAgreementTests` crosses the builder's answer against an
  independent oracle — the same member spelled on an ordinary parameter of the
  host type, where the arrow's rule never runs at all. The receiver ITSELF stays
  a name no slot has a type for: `Cancelled(self)`, `check self == …` and
  `Cancelled(Describe(self))` are **TRULIC2002**. **Breaking:** the last of those
  lowered and ran before this walk reached the target payload, so an arrow that
  passed the bare receiver to a function taking the host now fails
  `compile check` (`probes/994-bare-self-as-an-argument`).
  Five limits ride with the answer, and each is the emitter's rather than this
  walk's. A field is a read and not a call target, because the answer carries
  the member's KIND. A `contextual` callee taking the host first is not reached
  through the receiver: it emits as an extension method carrying capabilities
  the arrow's lowering supplies none of
  (`probes/994-transition-self-calls-a-contextual-function`). A callee whose
  first parameter is an ALIAS of the host is not reached either, because the
  UFCS spelling does not lower through an alias for ANY receiver — the same
  spelling on an ordinary parameter reaches the host compiler as CS1061
  (`probes/994-transition-self-calls-an-alias-first-function`). A GENERIC host
  reaches none of its host-first functions, because the receiver's type is the
  host's bare name and a signature may only mention a concrete instantiation —
  `TRULIC2091` forbids a generic function — so the two never meet structurally
  (`probes/994-transition-self-on-a-generic-host`). And a member a transition
  parameter or a capability shadows by name is WITHHELD.
  **Breaking:** that last one refuses an arrow that compiled before, where the
  shadowing parameter and the field share a type. Its cause is the typing owner
  rather than this walk: `Binding.ExpressionTypes.PeelValueAccess` peels the
  receiver to a bare name the parameter has already won, so admitting the
  spelling would ship a program the equality rule types from the PARAMETER and
  the emitter types from the FIELD. Binding `self` in the arrow's scope — the
  change that would stop the peel — costs the SMT tier its decision-table
  narrowing over `self.<field>` columns, which the three
  `DecisionTableGeneratorTests` narrowing properties measure as Verified →
  Refused, so the withhold is kept and recorded
  (`probes/994-transition-self-path-shadowed-by-a-parameter`).
  Writing through the receiver is a question the language does not answer —
  `with { self.Note: … }` reads its path as field names that no walk validates,
  and only the host compiler refuses the emitted update
  (`probes/994-transition-self-path-with-update`). A REJECTING call in an arrow
  is another: `compile check` passes and the emitted C# does not compile, in the
  payload and in the guard alike, because `TRULIC2027` walks function bodies and
  a transition entry carries no rejects clause for the rule to compare against
  (`probes/994-a-rejecting-call-in-an-arrow`).
- **An expression-shaped match arm body is checked (#594).**
  `match s { Point => zzzUndefined  _ => 0 }` passed `compile check` while the
  block-bodied spelling of the same arm was refused. `ParseMatchArmBody` wraps a
  plain expression arm in an `ExprStatement`, and the undefined-reference walk
  reached no statement at all, so every name under such an arm went unchecked at
  every position the analyzer reads. The walk now routes a node it does not name
  to the statement walk, which is also what makes a `match` inside a transition
  target payload reachable. The issue asked for a warning-first rollout; the
  corpus sweep over `examples/`, `stdlib/`, `patterns/`, `samples/`, the
  dogfooded modules and every probe moves one verdict, which is the probe #594
  filed, so the rule ships as the error it always was in the block-bodied
  spelling. **Breaking:** a downstream tree with a typo under an
  expression-shaped arm now fails `compile check` instead of the host compiler.
- **Branch results retain their owned type through intrinsic and UFCS calls.**
  An `if`, `match`, or decision table now supplies a result type when every
  branch resolves to the same declaration and nested arguments. Match arms and
  table rows use their binder-owned payload scope. A known intrinsic keeps its
  identity when an argument conversion cannot be planned, so emission stops at
  that intrinsic instead of treating it as a declared host member. Qualified
  example fields also retain their generic type arguments.
- **Expression results preserve their owned type through later consumers.**
  A `with` expression keeps its base type, and established operators keep their
  built-in result identity. List literals infer built-in numeric widening in
  either order. Alias/base mixtures name each compatible direct `List<T>`
  target. Other known mixtures require compatible elements or a compatible
  direct target. Untargeted known mixtures report `TRULIC2121`.
- **Type identity now survives intrinsic binding and boundary-parser emission.**
  The binder keeps each built-in, declaration, type parameter, and nested type
  argument tied to its declaring module. Intrinsic analysis, emission,
  mutation, completion, and governed-write checks consume the same resolved
  site facts. Boundary parsers use that identity for scalar, collection,
  generic, and alias-base dispatch. Generated parse calls now qualify their
  declared target, including scalar and list fields that share the target
  type's name (#731).
- **A comparison pattern's operand stopped at its head, and a labelled `check`
  lost its label to a parenthesis (#979, #880).** Two productions read less than
  the author wrote.
  - **The operand of `> value` is a postfix expression.** The parser read the
    operand at the atom alone, and the caller's postfix loop then attached the
    suffixes to the COMPARISON: `(> limits.Heavy) => 100` became
    `(_ > limits).Heavy`, which `compile check` accepted and the host compiler
    refused. The operand now takes its own `.member`, `[index]` and `(args)`
    suffixes, so `> limits.Heavy`, `> cap(zone)` and `> rows[0].Qty` each read
    as one operand, and `compile format` writes them back without the
    parentheses it needed before. The heads the operand admits do not move, and
    every other form keeps the parse diagnostic it had. A `match` over such an
    operand now draws TRULIC2030, the same code the same match over a literal
    draws, in place of TRULIC2102. §4.7.2 states the grammar, and the two limits
    below it that nothing enforces: a non-constant operand reaches the host
    compiler, which is the wider pattern-constantness gap #880 owns, and so does
    a comparison predicate over a `String` subject.
  - **`check "at-least-18" (value >= 18)` keeps its label.** A leading string is
    the label only when the token after it cannot continue the condition, and
    that list was hand-written. It now asks one question — does the language
    define an expression that continues from a `String` through the token — and
    reads the binary half from the scalar table TRULIC2117 raises on, so a
    `String` pair added there reaches the parser with no second edit. The
    readings that move: a `(` opens the condition, because nothing is callable
    through a string literal, so the label survives where before it became a
    call head and the emitted C# called a string; a `&&` or a `||` leaves the
    string as the label and the parse reports the operator, where before
    `check "lbl" && (value > 0)` passed `compile check` and emitted
    `("lbl" && (value > 0))`, which the host compiler refuses; a `*` or a `/`
    is refused at the same position rather than by TRULIC2117; and a `rejects`
    straight after the label is a parse error naming the missing condition,
    where before the label became a `String` condition the emitted guard
    negated. The tokens a `String` genuinely continues through — `+`, the
    comparisons, `.` and `[` — keep the string as the condition, so
    `check "US" == country` and `check "x".length > 0` are unchanged, and the
    question is asked of an OPERATOR rather than of a token whose text spells
    one, so a second string literal after the label leaves it alone. A `-` is
    held against the rule while a `check` condition may hold a non-`Boolean`.
    §3.6.4 states all of it.
  - **`compile format` writes the label back with the condition it had.** The
    printer wrote the label and then the bare condition, so a condition the
    parser reads as a continuation of the label string came back bound to the
    label: `check "in-range" (-value < 0)` — the form §3.6.4 prescribes — became
    `check "in-range" -value < 0`, which the same CLI then refused with
    TRULIC2117, and a second pass moved the bytes again. The printer now asks
    the parser's own question of the first token it is about to write, and
    parenthesizes a condition that question claims. One rule, both directions.
- **A `with` update laundered a governance tag (#979).** `u with { Note:
  u.Email }` moved `@PII` data into an untagged field and reported nothing,
  while the same flow written as a construction drew `TRULIC2023`. The
  propagation check ran for a construction only. One check now answers both
  spellings, so an update draws the diagnostic at its own site, with the same
  message and the same severity. The check reads the declared type of the
  updated value to name the fields the update writes, and where no declared
  type answers it reports nothing rather than name a type it did not resolve.
  A `with` update inside a transition arrow or a projection handler is still
  silent, because taint analysis walks a module's functions and nothing else;
  `probes/979-a-with-update-in-a-transition-arrow` measures that.
- **`Decimal` overflow reached no verdict, in either tier (#979, #910).** A
  `Decimal` throws when a result leaves its range, and neither tier said so.
  - **A conjecture over an overflowing body ended the run.** The sampler caught
    three exception types, and the host's `OverflowException` was not one, so
    `compile verify` exited 255 with no table and no row. The seam is now
    total: an exception in the closed defect set (ADR-0009) is a counter-example
    and the row is `failed` with the defect named, and every other exception a
    sample raises is a limit of the sampler, so the row is `unverified` and
    carries the raised type, message and assignment. A sample the claim's own
    DOMAIN cannot be evaluated on is neither: the `where` clause and a
    binding's alias `check` clauses say which inputs the claim is about, so
    such a sample is excluded as a false filter excludes it, and the row
    reports how many were left out. No sample takes the process
    down. The sampler also raises the defect at the arithmetic itself, so a
    `Decimal` product outside the range reads `defect (arithmetic overflow) …
    result exceeds the Decimal range` beside the counter-example. A fault raised
    before any sample is drawn is `unverified` whatever its type: nothing of the
    program ran, so nothing can be a counter-example to it.
  - **A conjecture could not witness an overflow that needed two large
    operands.** The `Decimal` generator's widest draw was a magnitude of 1024
    against a range near `7.9 × 10²⁸` — the same clamp ADR-0009 removed for
    `Integer` — and the boundary interleave gave each binding a fixed offset, so
    two bindings could never hold two same-sign extremes at once. `a * a` and
    `a + b` were `refused` in the proof tier and `verified` in this one, for
    `Integer` as well as `Decimal`. Every numeric boundary set is now DERIVED
    from the type's range model, carrying its extremes, a magnitude whose square
    leaves the range, and (for `Decimal`) the scale extreme; and the cases walk
    the boundaries under one schedule, whose radix is the widest table so
    bindings with tables of different sizes are crossed, and whose independent
    digits go to the WIDEST tables — a narrow one spends a whole digit on a
    factor of two, so three `Boolean` bindings in front of two `Integer` ones
    would otherwise take every digit and leave the numbers on one coordinate. A
    `Boolean` carries a written-out table for the same reason, so both of its
    values are paired with each numeric boundary rather than left to the random
    arm's coin. A refined alias contributes the values its `check` clauses name,
    in the sign the clause wrote them, with a unit-step neighbour and the
    ADJACENT representable one — a strict `value < 100.0` admits
    `99.99999999999999999999999999` and nothing between, and the step is widened
    from the type's finest until it moves the value, because a `Decimal` absorbs
    that step near a larger magnitude. A run that stops inside the phase now
    says so on the row, because a truncated sweep otherwise reads like a
    completed one, and the phase length saturates rather than wrapping, so an
    oversized phase stays active instead of falling silently to the random arm.
  - **The defect label is a dogfooded decision.** `DefectLabel` in
    `VerificationPolicy.trulic` names the phrase per ADR-0009 kind, so the
    mapping runs its verify rows in CI and ships its rendered documentation, and
    its three rows join the module's mutation ORACLE (74 verified rows to 77),
    which strengthens the gate over every other declaration in it. The catalog
    derives no variant from a `match` returning string literals, so the gate
    does not perturb this function itself. `RuntimeDefects.Label` is the
    vocabulary bridge, as `VerificationStatePolicy` is for the four-state
    model.
  - **The rounding limit is pinned at both ends of the range, and the two ends
    part in opposite directions.** The proof tier reasons over exact rationals
    and does not model the scale reduction. At the far end that is conservative:
    `a + 0.1` at the maximum returns the maximum unchanged, and the tier refuses
    an overflow no run reaches. Near zero it is not: the tier proves an identity
    the run rounds away, so `a * 0.5` is `Verified` while the conjecture tier
    reports `Failed` at `1e-28` — a `Verified` a run falsifies, inherited under
    #910 rather than fixed here. Both are pinned; only the far end is the safe
    direction. The `Overflow` and `Rounding` rows of language reference §3.1.4
    are ordered to match, because a host rounds before it throws.
  - **The defect set has one home.** `Trulic.Verification.RuntimeDefects` maps a
    host exception to an ADR-0009 kind and a kind to the name a verdict prints,
    in the execution core rather than in the solver tier; the sampler and the
    proof tier both read it. A `verify` ROW still does not: the emitted delegate
    catches first and reports `unverified` carrying the host message, so a
    defect a row reaches is named differently from one a conjecture reaches.
    That divergence is pinned and belongs to #941.
  - **A claim's own antecedent raises no defect obligation.** The `where` clause,
    a binding's refined-alias `check` clauses and a projected FIELD's alias
    `check` clauses state the claim's DOMAIN — the third of the three being
    proof-tier only, because a conjecture cannot bind a shape and so never
    reaches a field projection — and that domain excludes every input the
    antecedent itself cannot be evaluated on. The proof tier now
    ASSUMES each antecedent term stayed inside its type's range instead of
    proving it did, which is the same rule the sampler reads as exclusion. It is
    a rule about what a claim means, not about what the emitter lowers: a
    `where` clause reaches no generated code and an alias `check` does, and the
    domain is the same either way. The rule reaches every obligation the
    antecedent SHARES with the body or a row, because a shared term is one term;
    a term the antecedent does not name keeps its obligation. Each assumption
    carries the antecedent's OWN short-circuit guard, which says which values
    the antecedent evaluates that term for: a `check` that reads
    `value > 100.0 || value * value >= 0.0` admits the maximum through its left
    operand, so the square is assumed in range only where the check computes it.
    A guard from the BRANCH that happened to read a field first is not part of
    that and does not ride along — the field's axiom is recorded once for every
    path. The slot seam still declines inside an antecedent: it reports what the
    encoder cannot READ, which the position does not change.
  - **The proof twin of the same body reported `Verified`.** `TrackArithmetic`
    recorded an overflow obligation for an integer result only, so `Real`
    arithmetic was unbounded in the encoding while the host threw. Every `Real`
    `+`, `-` and `*` result now carries the ADR-0009 obligation against the
    `Decimal` value bound (`±(2⁹⁶ − 1)`, language reference §3.1.4). A
    quantified `Decimal` input and a `Decimal` field projection are assumed
    inside that range, as a timeline input is assumed inside its host domain, so
    `a * 0.5` still discharges. An unbounded `a + b` is now **Refused** with
    **TRULIC3016** and the bound-the-input hint, which is what the integer
    sibling already reported.
  - **The corpus moved by one claim.** `examples/PropertyVerification.trulic`'s
    `Sum` proof "addition commutes" carried no `where` bound and is over a body
    that overflows. Its parameters take a refined alias that states the domain
    once, so the example teaches the remedy that belongs in a domain model
    beside the `where` clause its `Integer` sibling carries. That alias adds one
    check VC of its own, so `examples/` reports 98 Verified where it reported 97
    — one moved claim and one added obligation, not two moved claims. `stdlib/`
    and `patterns/` declare no `proof` or `conjecture`, so neither could move.
  - Language reference §3.1.4 now states `Decimal`'s precision, scale, range and
    overflow rule as Trulic's own contract, with the rounding rule marked
    inherited and open under #910; §4.8.8, §6.9.2, §6.9.3 and §6.10 cite it.
    The range is `2⁹⁶ − 1` because the model says so, and the toolchain asserts
    the host agrees rather than reading the number off it.

- **A `rejects` verify row now compares the member it names, and the payload it
  writes (#967, #979).** The manifest type-tested one spelling of four. A row
  that named a member bare (`(1) rejects Forbidden`), positionally
  (`rejects Forbidden(9)`) or with a braced payload
  (`rejects Forbidden { Limit: 9 }`) emitted no test at all, so it reported
  `Verified` for any rejection the call produced — a false `Verified` on a
  claim that does not hold. A payload was never read, so
  `(11) rejects LimitError.TooBig { Max: 9 }` passed against a rejection
  carrying `Max: 10`.
  - Every spelling now resolves through `RejectionForms`, the owner
    `ContractValidator` already read, so the count of what a module verifies
    and the check the row emits name one member. `RejectionWitnessIndex` reads
    it too: a braced row credited no witness, and the rejection-completeness
    claim fell to the solver for a member a passing row had produced.
  - A payload field the row writes is compared under that field's declared
    equality, the rule §3.7.5 states for `==`. A row that writes no payload
    states the member alone, and a braced row states nothing about the fields
    it omits — the partial rule an `emits` event already follows.
  - A payload field is a TARGET-TYPED position: the expectation is declared at
    the field's declared type and lowered into it by the same coercion owner
    that types a field of a body construction, then compared with
    the runtime's own `TrulicEquality.AreEqual<T>` over that type — where
    §3.7.5 is implemented. So the conversions a slot
    takes are the language's, and a value the slot cannot hold is refused
    exactly where a construction at that slot is refused — the manifest holds
    no separate rule deciding which pairs it will compare. An alias whose
    `check` refuses the value at run time leaves the row `Unverified` naming
    the field, which is the answer a construct expectation's alias-typed field
    already gave.
  - A failing row reports the member the call produced against the member the
    row named. A payload mismatch reports the two values with
    `<Member>.<Field>` as the site. The expected slot previously carried the
    generated C# type name (`OrderError.Variants.NotDraft`); it now carries the
    member.
  - A bare member is a member of the DECLARED channel and of nothing else, so
    the spelling is total: a second visible error type declaring the same
    member name changes no answer. Before, an ambiguous bare name resolved to
    nothing, so a payload field the member does not declare was dropped in
    silence and two contradicting rows both reported `Verified`.
  - An expectation payload may not ADMIT what no analyzer reads. The totality
    exemption above lets a partial payload through, so a multi-segment path
    (`{ Info.Code: 7 }`) or a field written twice would travel to the emitter,
    which pairs a payload item with ONE declared field and drops the rest — a
    row reporting a verdict over a condition nothing compared. Both are refused
    (**TRULIC2070**) for a `rejects` payload AND an `emits` one, in the same
    words.
  - A `rejects` expectation applies its member to ONE argument list. A chained
    application (`Boom(1)(2)`) resolved the inner call and then overwrote its
    payload with the outer list, so the row asserted whichever list came last
    and nothing reported the spelling; it is refused where it is written.
  - Whether a slot name IS the built-in it spells is one answer, held by
    `NumericNarrowingAnalyzer`, and read by both the construction rule and the
    row rule. It is a VISIBILITY question: an alias a selective import excludes
    no longer shadows the built-in whose name it shares, so
    `S { Count: "nine" }` and `rejects Bad { X: "nine" }` at an `Integer` slot
    are refused together instead of one passing and the other not.
  - A rejection HEAD is exempt from call rewriting by POSITION in `UfcsRewriter`
    too, so a member whose name a visible function shares stays the member
    rather than becoming that function's emitted class.
  - The closed-rejection-set rule reads which union a `reject` NAMES even when
    the application is chained: that question is decidable whether or not the
    spelling is well formed, and dropping the use let a member of another union
    past the rule entirely.
  - A projection's handler tally credits an event spelling only where it
    carries its OWNER — unchanged from the released behaviour, and stated here
    because the rule now lives with the spelling owner rather than in a switch
    of its own. A bare head — `[A(1)]` — is equally a call to a module
    function, so crediting the handler that shares its spelling would silence
    that handler's `TRULIC3001` over a row which ran a different one, and the
    emitter does not lower the bare spelling either. A bare list therefore
    over-fires: deciding a bare head means typing an event list in the
    consuming scope, and lowering it with it (#600, #689). A BRACED head is
    credited, and a same-module `shape` of that name re-roots it — the
    under-fire direction, equally unchanged
    (`probes/989-braced-event-head-a-shape-re-roots`).
  - A domain's EFFECTIVE members depend on project-wide facts — an error another
    module uses as a transitions channel carries `InvalidState` in the emitted
    type — so the rule runs over the project set. What a name may SPELL stays
    import-filtered, and a row naming the injected member in the error's own
    declaring module resolves instead of drawing **TRULIC3004**.
  - A payload value's BARE HEAD is resolved from the SLOT (ADR-0030), not from
    a name set: a variant of the field's declared type takes that type as its
    qualifier, and a call to a module function takes the emitted functions
    class. Both spellings of a variant go the same way, the fieldless one
    (`Wrap { Inner: Flat }`) included — binding only the call head left the
    bare name unqualified and the emitted module failed Roslyn with `CS0103`,
    costing every row in it. The slot is read at the END of its alias chain,
    over the module AND its import closure, so a slot declared
    `type Kind: Code` IS the union `Code` whether `Kind` is declared here or in
    a module this one imports.
  - BELOW a payload item's root there is no slot, and the rule is the BODY's:
    a bare call-with-arguments is the function. The manifest's own by-name veto
    is a rule the body does not have, and applying it below the root left a
    colliding sibling call (`Bad { Max: Bump(6) + 1 }`, where `Bump` is both a
    variant and a function) bare for Roslyn while the same expression in a
    body construction built.
  - `docs/language-reference.md` §6.1.3 states what each spelling asserts and
    what is compared, with an executed example.
- **`compile check` refuses a verify row that names a rejection nothing can
  produce (#743).** Nothing resolved the error name a `rejects` row wrote, so
  a nonexistent type reached Roslyn as `CS0246`/`CS0103` over generated C# the
  author never wrote. `RejectionRowAnalyzer` resolves the member against the
  channel the subject returns and reports before the run every row that can
  never hold: an owner no visible type declares, or one behind a qualifier the
  module does not bind (**TRULIC2001**), a member the channel does not carry
  (**TRULIC3004**), a payload field the member does not declare or names twice
  (**TRULIC2070**), a positional payload over a member of two or more fields
  (**TRULIC2067**), a positional payload of the wrong length (**TRULIC2096**),
  a payload value at a governed scalar slot the slot rule already refuses for a
  construction (**TRULIC2115**), and a
  row whose subject declares no channel (**TRULIC2007**). A qualified owner
  resolves as a PAIR through `ImportBindings` — the qualifier names a module,
  and the type is that module's declaration of the name — rather than by taking
  the owner's last segment and looking it up by name. Measured, the difference
  was two rows that reported `Verified` while comparing nothing: one naming a
  type a selective import leaves out (`L.Hidden.Boom` under
  `import … as L { Other }`) and one behind a qualifier the module never bound
  (`Nowhere.Mine.Boom`). Both now draw **TRULIC2001**, naming the owner as
  written rather than only its last segment.
  A member of another visible error type is a false claim
  rather than a malformed program, so it builds and the row reports `Failed`
  naming the channel. §3.6.1 now names the synthesized `InvalidStateError`
  channel and shows a rejection row asserting its `InvalidState` member.
- **An expectation no longer owes a field it does not name.** `TRULIC2070`
  read a `rejects` value and an `emits` event as CONSTRUCTIONS, so a partial
  payload was refused and the "Partial Matching" rule §7.5 documents could not
  be written. An expectation states which fields must match and builds no
  value, so the totality requirement no longer applies to those two positions;
  every other position constructs and is unchanged, including a construction
  nested INSIDE a payload. §3.5.1 states the rule where an author first meets
  the brace, and `TRULIC2070`'s own summary states it too.
- **A partial pattern no longer counts as covering its variant (#979).**
  `match s { Rect { Width: 1, Height: 1 } => 1  Circle(r) => r * r }` passed
  `compile check` with no diagnostic, and every `Rect` whose width is not 1
  reached the fallback codegen synthesises and threw
  `InvalidOperationException("Non-exhaustive match")` at run time. The rule
  read the variant NAME the arm concerns, which resolves the subject's union
  and says nothing about coverage. It now asks
  `MatchArmSubsumption.CoveredVariants`, which **TRULIC2097** asks as well, so
  the error and the warning give one answer; the redundant-arm warning and the
  emitter's dead-arm drop keep the per-arm reading, because the emitter holds
  no declared types. **TRULIC2077** names `Rect` at check time. The same defect
  reached the positional form, `Circle(3)`. A `help:` line separates an arm
  that constrains a field from a variant no arm names, and reference §4.7.6
  states what covers a variant per pattern shape and per closure form.
- **Arms that close a payload field between them cover the variant (#696).**
  `match f { On { V: true } => 1  On { V: false } => 2  Off => 0 }` drew
  **TRULIC2077** although no input can reach the fallback: coverage was read
  one arm at a time, so the toolchain gave two answers to "do these two
  literals exhaust a `Boolean`" depending on whether the value was the subject
  or a payload field. Coverage is now read across the arms that name one
  variant, over the closure forms that already close a subject — an unguarded
  `true`/`false` pair, and a total `Some` beside a `None`. A nested union's
  variants, a relational pair, two constrained fields and any field declared
  through an alias stay uncredited — the credit follows what codegen lowers, so
  a closure the host cannot express is not one `compile check` may go silent
  over. §4.7.6 lists each decline with its reason.
- **A `match` on an alias of a union is checked (#696).** `type StatusAlias:
  Status` made the subject unresolvable, so the whole variant loop was dropped
  and `match s { Draft => 0 }` passed `compile check` and threw at run time —
  the same defect the first entry fixes, one indirection away. Subject
  resolution now walks the alias chain, which is the walk `TRULIC2097` and
  `TRULIC2102` already took.
- **The variant diagnostic names the union the binder named (#696).** Where a
  subject reached the consumer only as an alias, the union was inferred from
  the arm names instead: a consumer holding one unrelated union with those
  names drew `Match on 'Other' does not cover variant 'Extra'` on a total
  program, over a union the match never mentions and on a code no
  configuration can demote — while **TRULIC2097**, which asks the binder, was
  correctly silent. Where two such unions were visible the inference declined
  and the check was skipped whole, so a partial arm passed and threw at run
  time. The union the binder named now answers which variants exist, whose
  payloads close a field, and what the message prints, and it is resolved in
  the module that DECLARED it. **Only those two rules.** Which type a payload
  FIELD has is still read in the consuming scope, because the emitter renders a
  variant pattern by the union's simple name, so a consumer declaring its own
  `Status` beside an alias of another one gets a `TRULIC2101` about its own
  field — a refusal that is wrong about its reason and is the only thing keeping
  that program away from a host error. `probes/990-same-named-union-literal-refusal`
  and `probes/990-alias-bound-payload-literal` record both directions; #644's
  own fork decides them, under #691. A BUILT-IN union declares itself and has
  no module, so it answers from its own domain: a consumer that declares its
  own `union DayOfWeek` beside an imported `type Weekday: DayOfWeek` would
  otherwise draw **TRULIC2077** for the consumer's variants over a total
  Monday-to-Sunday match.
- **Three legal programs the compiler turned away, on codes `trulic.json`
  cannot demote (#979).** Each drew a band-2 error no configuration can
  override.
  - **A short-circuit guard now reaches the operand it guards.**
    `pure Safe(a: Decimal, d: Decimal): Boolean { return d != 0.0 && a / d >
    1.0; }` drew **TRULIC2053**. The divisor walk threaded facts into `match`,
    `table` and lambda children only, so the right operand of `&&` was read
    with the outer facts. The left operand's facts now hold entering the right
    one, and the dual holds for `||` — the host runs the right operand only in
    that case, and the keyword spellings `and` and `or` take the same rule
    from one vocabulary the three fact-walk sites share.
    **TRULIC2053**'s help text now names a remedy for every position the rule
    reaches (#885): a block-bodied match arm takes the early return, an `if`
    expression guards a division that sits in any expression, and the
    short-circuit operand guards one where the position holds a `Boolean` —
    the rewrite makes the position's value a `Boolean`, which **TRULIC2115**
    refuses anywhere else.
  - **A pattern head spelled like the enclosing function is no longer a call
    edge.** `pure Ready(s: Signal)` matching on `Ready(a)` drew **TRULIC2038**
    `cycle: Ready → Ready`. A pattern is a binder, not a call site
    ([ADR-0030](docs/adr/0030-a-call-head-is-a-spelling-not-a-call.md)), so the
    call-graph walk rides the evaluated walk and skips the pattern positions.
    The same walk feeds extern taint, so an extern spelled in a pattern head no
    longer marks the function as reaching the boundary — a published
    `reachesExtern` field, so a spec that matches on a variant sharing an
    extern's spelling sees its generated docs change. The construction walk
    beside it takes the same rule: a shape literal in a pattern destructures
    the subject, so `Positive { Value: 1 }` written inside a function that
    `Positive`'s own check calls is no longer a cycle. The proof-refusal walk
    takes the rule for its CALL question only: an extern spelled in a pattern
    head no longer refuses a proof, while a `rounded` division written there
    still does, because that question is about the text the encoder reads.
  - **A `verify` row no longer closes a termination cycle.** Two functions
    whose rows call across each other drew **TRULIC2038** on both, and a row
    naming the function it verifies drew it alone. A row asserts a claim about
    the function rather than calling it: the row evaluates its call once
    against the bodies, so every chain it reaches is already in the graph. The
    call graph carries no verify-row edges, which also accepts the idempotence
    claim `(F(4)) == 4` — the `it(it(x))` spelling was already accepted.
- **A proof assumes a callee's `check` under the condition that reaches the
  call (#979).** The encoder read the enclosing function's BODY to decide
  whether an inlined callee's precondition could be assumed, and then applied
  that one answer everywhere. A call under a `proof` row's own `if` inherited
  it, so the callee's `check` became the whole row's antecedent, excluded every
  input that takes the other branch, and a claim false there reported
  `Verified` while its conjecture twin reported `Failed`. The tier now builds
  the guard as it descends — an `if` condition, its negation on the else side, a
  `&&` left operand, a negated `||` left operand, and the conjunction where they
  nest — and assumes `guard ⇒ check`. Nothing is dropped, so a true claim is
  never answered with a counter-example the callee rejects, and a claim the
  branch really does falsify still reports `Failed`. The `where` clause takes
  the same rule, so a branch there no longer restricts every row in the block.
  A `match`, a decision table and a lambda need no rule of their own: this tier
  reads none of the three in any position a claim reaches, so such a claim stays
  `Unverified` with **TRULIC3007** and no callee `check` is assumed inside one.
  Reference §6.9.2 states the rule, and §4.3 now records what the compiler does
  with a rejecting call today: as an operand it fails to compile, through a
  member access it compiles and reads the wrapper.
- **A `&&` or `||` bounds the arithmetic on its right (ADR-0009).** The same
  guard reaches the defect-freedom side: the right operand's overflow
  obligation is discharged under the left operand rather than over the whole
  domain, because the emitted C# short-circuits. `x < 1000 && x * x < 1000000`
  was `Refused` with **TRULIC3016** and is now answered, in a row, in a `where`
  clause and in a function body alike.
- **The coverage gate gives the same answer for the same commit (#925).**
  `dotnet-coverage merge` unioned conflicting per-line `<conditions>` sets in
  an order it did not fix, so eight merges of one set of reports gave seven
  branch totals and CI failed a commit at 92.43% then passed the same commit
  on a re-run. The `test` job now merges with ReportGenerator 5.5.11, pinned
  at the install, and takes the merge twice: the job compares the two
  `<coverage>` totals and fails when they differ, so the determinism is
  re-checked on every run. The step summary and both failure messages name
  the tool that counted the number. `MIN_BRANCH_COVERAGE` moves from 92.5 to
  90.5 in the same commit, because ReportGenerator keeps every condition
  record and counts about 8000 more branches and about 950 more lines for the
  same code; no coverage figure from before this commit compares with one
  after it. `WorkflowCoverageMergeTests` holds the version pin, the two
  merges, the read path, the named tool, and each threshold against the
  measurement recorded beside it. It also runs the comparison step against
  fixtures, so the failure path is executed rather than described.
- **The verification suite's memory follows the code, not the machine's load
  (#926).** `Trulic.Verification.Tests` held its peak in glibc malloc arenas.
  A non-main arena returns memory only by trimming its topmost heap, so each
  arena stayed at its high-water mark, and a busier machine gave the test host
  more threads, more arenas and a higher peak for the same tests — the suite
  passed on an idle box and was killed on a busy one.
  `Trulic.Verification.Tests.runsettings` now sets four `MALLOC_*` variables,
  `RunSettingsFilePath` applies that file to every `dotnet test` on the
  project, and `AllocatorSettingsTests` fails when the settings stop reaching
  the test host. `CONTRIBUTING.md` states the arena mechanism in place of
  accumulated native solver memory, and says that a managed-heap cap bounds a
  heap the growth was never in; `AGENTS.md`, the workflow comment and the run
  settings point at that section. The README names the exit code, not the crash
  dump, as what stops an aborted host from reading as a pass: a host the kernel
  kills for memory writes no dump.
  `VerificationPipeline.BuildReferences` reads the platform metadata once for
  the process instead of once per verification run, and the SMT encoder tests
  dispose their Z3 context on the failing path as well as on the passing one.

- **The VS Code grammar gives a `proof` block and a `conjecture` block a
  structural rule.** The keyword scoped through the `#keywords` fallback alone,
  so the label read as an ordinary string, the `forall` bindings and the braces
  took no scope, and the rows sat in no `meta` context. Two rules now scope the
  header and the body. The `proofBlock` comment states which header layouts they
  take and which fall to `#keywords` and the LSP's semantic tokens; `P13` in
  `vscode-extension/test/grammarScopes.test.ts` holds one group per clause of
  that contract, and pins the declined layouts too. `grammarTruncation.test.ts`
  cuts every claimed header at every character and asserts the declaration after
  it still scopes, so an unfinished header cannot swallow the file. A string
  literal now also ends at the line, as `Lexer.cs` ends one: an unterminated
  string used to take every line below it. Every other body recovers through
  the column-0 boundary named in the entry below. The corpus snapshots for
  `Orders.trulic` and `PropertyVerification.trulic` record the change to real
  source.

- **The VS Code grammar recovers a declaration body at the next top-level
  declaration.** An unclosed `{` in a shape, an entity, a union, an error, a
  trait, a projection, a `transitions` body, an example, an `implement` block,
  a `verify` body, a parameter list or the shared `#block` took every line
  below it to the end of the file, so one missing brace turned a whole module
  one colour. Every such rule now ends at a line that opens a top-level
  construct in column 0. The `#block` comment states the contract, and every
  other rule cites it. The word list is the parser's own: `compilerFacts.ts`
  reads the cases of `Parser.ParseDeclaration` plus the three file-header
  words, so a new declaration kind fails the grammar test instead of leaving
  the boundary short. `grammarTruncation.test.ts` cuts every corpus-shaped
  declaration it holds at every character, and asserts the declaration after
  each cut carries the scope stack it carries at the top of a file; it asserts
  its own source count, so the population cannot shrink in silence. `P15` in
  `vscode-extension/test/grammarScopes.test.ts` holds one case per body, the
  clause words that must not end a body, and a gate that asks every begin/end
  rule in the grammar whether it recovers or ends on its own line. Three
  limits: recovery happens in column 0 alone, so a file that indents its
  declarations gets none; a `rationale` body and a block comment take no exit,
  because free text may open a line with any word. No line of any tracked
  `.trulic` file changes scope.

- **The VS Code grammar scopes a `verify` header under the same contract as a
  `proof` header.** The label was optional where `Parser.ExpectVerifyName`
  requires one, an escaped quote inside a label ended the match, the opening
  brace carried no punctuation scope, and the `fulfills(...)` references were
  not escape-aware either. Both rules now scope a verify header on one line:
  the keyword, a required escape-aware label, an optional `fulfills(...)` list
  through the shared `#fulfillsCall`, and the brace. They also share one body
  rule instead of two copies. The `#verify` comment states the contract and
  names what falls to `#keywords` and the LSP's semantic tokens; `P14` in
  `grammarScopes.test.ts` holds one group per clause and pins each declined
  layout: a header over two lines, a block with no label, and a `fulfills`
  argument that is not a string. The corpus snapshots in `corpus.test.ts`
  record the change to real source: every line they move is a verify header's
  opening brace.

- **A field of refined-alias type carries its `check` into the solver
  (#946).** `order.Total` over `Total: Money` with `type Money: Decimal
  check value >= 0.0` ranged over the whole base sort, so a true claim over
  it reported `Failed` with a negative total no `Order` can hold, and the
  verdict was cached. `SmtExprEncoder` now asserts every clause along the
  field's alias chain against the projection as a domain axiom, the seam a
  timeline field's host range already travels through, and the proof tier,
  match exhaustiveness, check satisfiability and rejection producibility all
  pass the resolver. `FieldAliasCheckAssumptionTests` pins the fix, an alias
  chain, and a control over a plain `Decimal` field.

### Changed

- **The README example carries a `proof`, and the docs say when to write
  one.** `AmountDue` in `examples/Orders.trulic` states that a zero discount
  leaves the total unchanged, and the SMT tier discharges it for every
  `Order`; the README block, `ReadmeExampleTests` and
  `docs/generated/examples/Commerce.Orders.md` follow the file. The usage
  guide's §7a gains "When to use which": the order in which to reach for
  `verify`, `proof` and `conjecture`, and what neither upper tier can state
  yet. Language reference §6.9.4 no longer claims a `proof` discharges a
  rejection obligation. The obligation checker reads `verify` blocks alone,
  and the SMT tier does not encode a `rejects` expectation.
- **The README example is a gated module, not prose.** `examples/Orders.trulic`
  holds the module the README shows: an entity with a transitions block, a
  pure function, and a contextual function. `ReadmeExampleTests` holds the
  README's quotation equal to the file, compares the quoted `Pay` body with
  the emitter's output, checks every member the abridged surface names against
  the emitted C#, and compiles and runs the host program against that C#,
  comparing its output with the lines the README quotes. The block carries the
  `emit` flag, so the docs-snippet gate runs its eight verify rows, and the
  docs-drift gate renders `docs/generated/examples/Commerce.Orders.md` from
  it. The README links to both.

- **The probe corpus moves from `probes/` to
  `src/Trulic.Compiler.Tests.E2E/probes/`**, beside `ProbeCorpusTests`, which
  is its only gate. A probe is still cited as `probes/<id>`, and
  `CitationIntegrityTests` resolves that form against the new directory. The
  repository root now shows the product, not a test corpus.
- **The README and Getting Started no longer describe an install that does not
  exist.** No package is on NuGet and no extension is on the VS Code
  Marketplace, so both documents build the toolchain from a clone: `dotnet
  build` for the source generator, `dotnet pack` plus `dotnet tool install
  --add-source` for the CLI. The README opens with what the language is, one
  example, the build commands, and a statement of how the toolchain is built
  and gated. The mutation badge and shard table keep their markers and move to
  the end of the file; the weekly job rewrites them in place.
- **Code comments state constraints, not review history.** Comments that
  recorded which review round, reviewer, or earlier revision produced a rule
  now state the rule alone. Citations to tests, probes, ADRs, and the issues
  that hold a decision stay.

- **Microsoft.Z3 moves from 4.11.2 to 5.1.0, and the package comes from the
  upstream release** (#832, [ADR-0031](docs/adr/0031-solver-package-from-the-upstream-release.md)).
  nuget.org carries no `Microsoft.Z3` past 4.12.2, published 2023-05-12, so the
  4.16.0 step #832 asked for is on no feed at all. Upstream does release 5.1.0
  and attaches `Microsoft.Z3.5.1.0.nupkg` to it. The build now fetches that
  asset into `artifacts/z3-feed/` at restore time, checks it against a pinned
  SHA-256, and stops on a mismatch; a root `nuget.config` clears every inherited
  source, names the local feed and nuget.org, and maps `Microsoft.Z3` to the
  local feed alone. A first build in a clean tree therefore needs `github.com`
  and fetches the package once, 64,994,521 bytes. `CONTRIBUTING.md` states that
  prerequisite, and `Z3PackageAcquisitionTests` drives the checksum gate red.

  **A mapping is what makes a source skippable**: NuGet reads no source that the
  restore in hand maps nothing to. That is what keeps a solver-free restore off
  a feed directory the acquisition never made, which otherwise fails `NU1301` on
  any cold package cache. The same rule cuts the other way once a mapping
  exists, because a mapping is inherited and `clear` resets sources and not
  mappings: an unmapped source stops being read at all, which is how the probe
  of ADR-0023 lost its own feed. It maps that feed now, and
  `NuGetConfigMappingTests` holds the rule over every `nuget.config` git
  tracks.

  The fetch stages under a name unique to the invocation, so two restores of one
  tree no longer delete each other's download and fail both. The version the
  fetch reads must resolve to exactly one `PackageVersion`, so a missing, empty
  or duplicated entry stops with that sentence rather than with a 404 on a
  malformed release URL.

  **No call site changed.** The twenty managed members 5.1.0 removes are all
  reference-counting plumbing (`Context.*_DRQ`, `IDecRefQueue`,
  `Tactic.DecRefQueue`, `Deprecated`), which this repository never used. Every
  suite passes and the solution builds with no warning.

  **The native payload grows 2.26x**, from 70,512,392 bytes over three runtime
  identifiers to 159,286,784 bytes over six — `linux-arm64`, `osx-arm64` and
  `win-arm64` are new. The `no-solver-probe` gate of ADR-0023 is unaffected: it
  measured byte-identical either way, because an adopter takes
  `Trulic.Verification.Execution`, which carries no solver.

### Added

- **The citation gate's prose half is pinned against a document the
  repository does not track (#927).**
  `CitationIntegrityTests.AnUntrackedDocumentInTheCheckout_ReddensNeitherCitationGate`
  plants an untracked Markdown file under `.claude/worktrees/`, where this
  tooling puts its agent worktrees, and requires the prose population to
  exclude it and both citation gates to stay green. #889 made the population
  git's; nothing held it there.

- **A corpus snapshot and an HTML preview for the VS Code grammar.**
  `vscode-extension/test/corpus.test.ts` tokenizes every `examples/*.trulic`
  file through the shipped grammar and holds one snapshot per example, as one
  line of source and one line of `"token"→scope`. A grammar edit that changes
  how a real file looks now shows a diff a reviewer reads; `npx vitest run -u`
  regenerates the snapshots after that read. `vscode-extension/test/sweep.test.ts`
  states four invariants over every tracked `.trulic` file, not only the eleven
  the snapshot holds: no lexer keyword loses its colour, no word outside
  `Token.Keywords` gains a keyword colour, no generic type runs over a value,
  and no built-in type reads as a union variant. Git supplies the population,
  and the lexer and the symbol table supply the two name sets, so no list here
  is a copy. Each invariant is also a predicate that
  `test/grammarInvariants.test.ts` hands a violating token, because a sweep over
  a clean corpus cannot say whether its own check would notice one. `npm run preview` renders the same corpus to one self-contained
  page at `vscode-extension/out/preview.html`, with one colour per scope family,
  a legend, and a tooltip that names the exact scope of a token. The page is
  generated on demand and is never committed.

- **`compile docs` writes a `README.md` indexing the modules it rendered**
  (#787). A Markdown run wrote one page per module and nothing naming the entry
  point, so a reader who opened the output directory got a flat list of file
  names and had to open every page to find the one they wanted. On a directory
  view the situation was worse than flat: `README.md` is the file such a view
  renders, and no run wrote one, so the directory rendered nothing at all.
  **The page is one sorted table**, `Module | Summary | Status`. The summary is
  the module rationale's first sentence, flattened to a line and neither capped
  nor elided: a cap invents a width, and an ellipsis hides prose the reader
  cannot reach from that page, so a long opening sentence renders long and the
  cost lands on whoever wrote it. A module with no rationale reads
  `_no rationale_` rather than an empty cell or a declaration count — a count
  answers a question nobody asked and lets an undocumented module skim past as
  though it were documented. A module that declares a `rationale` block and
  leaves it empty reads `_empty rationale_`, because the page renders a
  Rationale section for it and "no rationale" would contradict that. The status column carries the worst outcome across
  the module's claims, by the same `failed > unverified > refused > verified`
  precedence a verify block uses across its assertions, and a module nobody
  made a claim about reads `_no claims_`, which is a different statement from
  all four. A module that declares a claim and got no outcome for it — a run
  whose verification could not produce rows, such as one that fails to emit —
  reads `_no result_`. Verification not answering is not the same fact as
  nothing being claimed, and reporting the first as the second states
  something false about the source. The fold is total over the claims a
  module declares, so a badge never says more than the run established: a
  module that carries an answered claim beside an unanswered one folds the
  missing outcome in as `unverified` — the only state in the four-state model
  that does not overstate an unanswered claim — so it cannot read `verified`,
  while a `failed` still outranks it and stays visible.
  A claim counts wherever it hangs: a `transitions` verify block on a
  shape or an entity, and a projection's verify block, file their rows under the
  declaration rather than under a function, so a module whose transitions fail
  reads `failed` and not `verified`.
  **Those two claim tiers now carry their own outcome** on the module page and
  in `docs.json` (#504, doc-artifact schema 0.14). #504 deferred this for want
  of an artifact anchor to attach a status to, and #519 shipped the anchor
  without the status, so a module could read `failed` in the index while the
  page listed the offending claim unmarked and the artifact carried no status
  for it at all — a verdict discoverable in one surface and contradicted by
  the other two. ADR-0024 sets the rule the fix follows: widen the per-claim
  surface, never silence the summary.
  Under `--no-verification-status` the column is **omitted entirely**
  rather than blanked: a blank cell under a status header reads as "verified",
  which is the rendering #407 exists to prevent, one altitude up. Links to
  `REQUIREMENTS.md` and `GOVERNANCE.md` appear only when the run writes them.
  The manifest records the page, so a stale index is deleted like any other
  artifact the tool stops producing, and an existing `README.md` in the output
  directory is overwritten like every other file the tool generates there —
  `--output` and `docs/getting-started.md` both now say so.
  The per-module fold lives beside `DocClaimStatusMap` in `Trulic.Verification`,
  the only assembly that reaches both the emitters' key scheme and the
  dogfooded `WorstOf`/`DocBadge` precedence; folding on the emitter's side
  would have meant a second copy of that precedence written in C#.
  Rendering is pinned by stated properties plus one 14-line golden, per the
  "state the property, keep a golden only where the property cannot be stated"
  rule — including that a `|` inside a rationale is escaped rather than
  silently splitting the row into extra columns. Every pipe is escaped, and
  only the pipe: the prose the emitter renders is Markdown the author wrote,
  so touching any other metacharacter shows a backslash nobody typed. One
  limit follows and is pinned rather than described — a backslash the author
  wrote immediately before a pipe is dropped from the rendered cell, and
  normalizing it away is not implementable, because a backslash run is
  decidable only by parity and the same loss then lands on `\\|` instead. A repo-wide index
  across `docs/generated/` is out of reach for any single run and is filed
  as #922.

- **BREAKING: `CalendarDuration`, and the two answers to "31 January plus one
  month"** (#798, ADR-0029). The last tier of the time model. A `Duration` is an
  exact count of ticks, so "90 minutes" means the same thing wherever it is
  added. "1 month" does not: it means something only against a calendar, and
  what it means depends on the day it is added to. The host hangs the second off
  `DateTime.AddMonths`, which clamps without being asked and records nothing
  about the choice. So the two are different types.
  **`CalendarDuration` carries years, months and days**, with a year folded into
  the month count at twelve months each, because nothing about the calendar
  makes a year anything else. Three constructors build one, and each takes
  ordinary expressions rather than literals: `CalendarDuration.Of(years, months,
  days)`, `CalendarDuration.Years(n)`, `CalendarDuration.Months(n)` and
  `CalendarDuration.Days(n)`. `Years(n)` is `Months(12n)` rather than a fourth
  count, and it is there because every slot of `Of` is an `Integer`, so a year
  count written in the month position is a program no diagnostic can refuse.
  The three arguments of `Of` need not agree in sign — `Of(0, 1, -1)` is "the
  day before the same day next month". `.text` renders a span as `P1Y2M3D` with
  each component carrying its own sign, and `P0D` for a span of nothing — which
  is ISO 8601 only where the components agree in sign, because ISO puts one
  sign before the `P` and `Of(0, 1, -1)` renders `P1M-1D`. There is no literal
  spelling. The `CalendarDuration.` surface is closed exactly as the `Zone.` one
  is: those four constructors plus `.text`, and every other member there is
  **`TRULIC2110`**, whose name is now `InvalidBuiltInConstructor` because the
  rule governs two built-ins rather than one.
  **"31 January plus one month" is a POLICY, so it is a member and not an
  operator.** `a.plus(span)` REJECTS `CalendarShiftFault` — a built-in error
  union closed at one kind, `NoSuchDayInMonth`, available everywhere without an
  import as `DaylightSavingFault` is. `a.plusClamping(span)` is the separately
  named total member, and it answers with the last day the shifted month does
  have: 29 February in a leap year and 28 in a common one. That is the same
  split #797 took for `.at(zone)` against `.atEarlier` / `.atLater`.
  **Rolling over to 1 March is not offered**, and §3.1 says why: no measured
  rule wants it, and a third answer makes every caller choose between two they
  do not already understand.
  **Months apply before days.** The order is observable: 31 January plus one
  month less one day is 27 February in a common year under that order and 28
  February under days-first, which moves to 30 January before the month shift
  and so has a day to spare. `CalendarShiftLawTests.MonthsApplyBeforeDays`
  computes both orders rather than pinning one.
  **Both zoneless labels take the shift.** `Date` and `DateTime` each carry a
  calendar, and a span carries no time of day, so a `DateTime`'s time rides
  along untouched. An `Instant` takes no calendar span at all: project it down
  with `.in(zone)`, shift the label, and convert back up.
  **`a.calendarDurationUntil(b)` measures a span** — whole months first, then
  the days left over, both counts carrying one sign. Over a `Date` it is the
  inverse of `plusClamping`; over a `DateTime` the round trip lands on `b`'s
  DATE wearing `a`'s clock, because a calendar span carries no time of day. The
  sweep crosses every date with three times of day rather than measuring at
  midnight only, which is the one dimension that separates the two receivers
  (`CalendarShiftLawTests.EverySpanBetweenTwoLabels_TakesTheFirstToTheSecondsDay`).
  It is NOT the inverse of `plus` on either receiver: the span from 31 January
  to 28 February is one month, and one month from 31 January names no date.
  **`plusClamping` is neither additive nor invertible, and
  `calendarDurationUntil` is not antisymmetric.** Clamping loses the day, so a
  schedule built one period at a time drifts from one measured from its anchor,
  and the span back is not the span out negated. §3.1 states all three beside
  the law that does hold, and `CalendarShiftLawTests` sweeps them — an unstated
  non-law reads as an assurance next to a stated one.
  **The end-of-period span composes into a trap.** `plus` tests the missing day
  BEFORE the day component is applied, so 31 January plus `Of(0, 1, -1)`
  refuses even though 27 February is what the span asks for and it exists.
  Write that span with `plusClamping`.
  **A span whose months are zero is still a span**, and there is no day-only
  shortcut. `a.daysUntil(b)` counts days, is total and exact, and the proof tier
  discharges it (#796).
  **The pair IS the provability split, and that is why there are two duration
  types.** A `proof` over `plus`, `plusClamping` or `calendarDurationUntil`
  reports `Refused`, naming `CalendarDuration` rather than a solver sort, while
  the same shape of claim over `daysUntil` or over `Instant - Instant`
  discharges. Equality over two spans still discharges: the name carries an
  uninterpreted sort, and `=` over two elements of one such sort says exactly
  what the emitted comparison does.
  **A date the host cannot represent throws**, as an out-of-range
  `Instant + Duration` does. It is a defect (ADR-0009), not a rejection kind.
  **`TRULIC2107`'s remedies name spellings that compile.** Three of them told
  authors to write a `CalendarDuration` and then said the language did not have
  one. Every one of those now names `a.plus(span)` or `a.plusClamping(span)`,
  and each named form is emit-compiled by a test rather than read.
  **`Date + CalendarDuration` is `TRULIC2107`** in either operand order, and so
  are `CalendarDuration + CalendarDuration`, `CalendarDuration * Integer` and a
  comparison of two spans: one month and thirty days agree on no date, so no
  comparison of two spans holds for every label they shift.

- **A civil label converts up to the timeline, and says when it cannot** (#797,
  ADR-0029). `local.at(zone)` takes a `DateTime` and gives the `Instant` it
  names in that zone. It is the mirror of `.in(zone)` and, unlike it, not
  total: a label inside a spring-forward gap never happened and a label inside
  an autumn overlap happened twice, so it rejects `SkippedByDaylightSaving` or
  `AmbiguousByDaylightSaving`. The host answers both cases without being asked
  — it throws for the first and silently picks standard time for the second —
  and neither answer is one the caller stated. The two kinds are the whole of
  `DaylightSavingFault`, a built-in error union available everywhere without an
  import, as `ExternFault` is.

  **The demonstration is asked for by the contract, and that is the point.**
  Prior art returns an option value or takes a disambiguation flag, both of
  which a caller may ignore and a test suite need never exercise. Here the kinds
  are the function's declared contract, so Contract Rejection Obligations
  (§6.6.1) ask a converting rule for a `verify` row producing each one: the
  author writes down a real gap label, a real overlap label, and the answer each
  gives. Delete a row and the build fails naming the kind (`TRULIC3002`).
  `docs/design-philosophy.md` §6 reads the rule as *Refuse Rather Than
  Pretend*.

  **`local.atEarlier(zone)` and `local.atLater(zone)` are TOTAL**, for an
  author who states a policy instead. They agree on every label that is neither
  skipped nor ambiguous; across an overlap they take the first and the second
  occurrence, and across a gap they shift the label back and forward past the
  jump. A rule that uses one declares no channel and owes no rejection row.

  Every answer comes from the bundled TZDB and an explicit `Zone`. Nothing
  reads the machine zone, and a `DateTime` still does not fit an `Instant` slot
  (`TRULIC2115`) — the conversion is a spelling an author writes, never one the
  compiler supplies.

- **The docs gate RUNS a snippet's rows** (#866, ADR-0017). A
  ```` ```trulic emit ```` block's `verify`, `proof` and `conjecture` rows now
  execute through `compile verify`, and a row that does not hold fails the
  build. The gate stopped at Roslyn before, so a documented rule could carry
  rows stating its behaviour, have them compile, and never have them
  evaluated — change the behaviour and the prose beside the rows went false
  while CI stayed green. An `emit` block whose rows cannot run says so with a
  `no-verify` flag, and no block needs one today. The executed set, the row
  count, the whole-module claims the gate deliberately leaves out, and the
  count of documented rows outside `emit` altogether are each pinned.

### Fixed

- **The VS Code grammar scopes what the lexer actually accepts.** The grammar
  covered every keyword and still mis-coloured real source, because a rule that
  is right at the top level can be absent from a declaration body. A shape or
  entity body carried no type rule, so `Total: Money` left `Money` plain. A
  union or error body scoped every identifier as a variant, so `Cancelled(Reason:
  String)` painted the field name and its type the same colour as the variant.
  A `verify`, `example`, `transitions` or `projection` body carried no operator
  rule, so the `==` of a top-level row lost its colour while the same row inside
  a shape kept it. The generic-type rule opened on any `<` after an upper-case
  word, so `Total < 50.00` in a predicate row opened a type argument list and
  swallowed the rest of the file. Numbers stopped at the first digit separator,
  missed a leading-dot decimal, and split a leading zero in two. The string rule
  accepted `\q` as an escape and highlighted only the `\x` of `\x41`. `from`,
  `context`, `traceId`, `Logging` and `moment` coloured as language words that
  the language does not have, while the real capabilities `Moment` and `CauseId`
  stay. Unary `!` and the `=` of a `let` had no scope. An import alias
  (`import Finance.Common.Rates as R`) had no scope. A rounding clause broken
  over two lines lost both `rounded` and the mode. The built-in errors
  `ExternFault`, `DaylightSavingFault` and `CalendarShiftFault` read as user
  types. A declaration keyword outside a well-formed header — `shape Foo<T>`
  with the brace on the next line, or `samples/bad/union-missing-braces.trulic`
  — stayed uncoloured. Each defect now has a case in
  `vscode-extension/test/grammarScopes.test.ts` that pins the scope inside the
  body where the defect lived.

- **An ordering the proof tier cannot state reports `Refused`, not
  `Unverified`** (#908). The guard that refuses such an ordering was keyed on
  the single name `DateTime`, so a `String` fell through it and reached the
  arithmetic path, which answered `Unverified` with `EncoderError` and the
  message "expected arithmetic operand, got String". §3.1.2 gives a `String` an
  ordering, so no analyzer rejects the program, and §6.9.3 makes `unverified` an
  error: a correct module failed the build, and the reason described a question
  the comparison never put. The guard now reads the PROPERTY it meant. This tier
  states an ordering over the whole-number and `Real` sorts alone, so a term of
  any other sort carries no ordering here whatever name it wears, and a new
  uninterpreted name cannot take the arithmetic path in silence. `DateTime`
  keeps its answer. `UnorderableSortRefusalTests` crosses every written type
  against both routes an ordering reaches the encoder by — a row expectation and
  a `where` clause — and asserts the verdict, the reason, and that the message
  names the author's type and never blames arithmetic.

  **Which types the LANGUAGE orders is a separate rule, and a row now asks it
  rather than answering alongside it.** An ordering states its operator in a
  `BinaryExpr` when you write it as a `where` clause, and in the row's
  comparison operator when you write it as a row. `ScalarArithmeticAnalyzer` and
  `TemporalArithmeticAnalyzer` walk `BinaryExpr` sites, so neither saw a row,
  and `ComparisonOperatorAnalyzer` answered for one with a rule of its own —
  which held a hard-coded orderless set of a single name, `Bytes`, and read only
  `verify` and `conjecture` blocks. So `Uuid >= Uuid` was an error written one
  way and silent written the other.

  `ComparisonOperatorAnalyzer` raises no diagnostic of its own now. It builds
  the comparison a row states — the subject applied to the row's inputs
  (ADR-0012), against the row's expected value, in the scope
  `ExpressionRootEnumerator.ClaimScope` gives the claim — and hands it to both
  owners. The scope comes from that owner rather than a copy, so a row whose
  comparand is a parameter the `forall` does not quantify reads as its `where`
  twin reads: a `proof` sees its function's parameters.

  **The binder types a total compile-time constructor written as a VALUE.**
  `Bytes.Empty` and `Uuid.Empty` parse as bare qualified names, so the
  intrinsic-CALL table never saw them, and nothing typed them. Every rule that
  reads an operand PAIR then declined a comparison against one, on either
  spelling: a `Bytes` ordering reached the emitter's own refusal — the throw
  whose comment calls itself unreachable — and a `Uuid` ordering reached the
  host and COMPILED, into `Guid`'s order, which this language never defined, and
  the proof tier reported it `Verified`. The emitter publishes the value table
  beside the call table it already published for the binder, so the type read
  and the value built come from one list.

  **An ordering over a name that carries none is refused whatever the other side
  is.** The pair rule needs both operands determined, which is right for a
  question about a PAIR. This one is not: a name the tables refuse every
  ordering over refuses it against every partner, so a partner the binder
  declines to type — a `rejects`-bearing or `extern` callee, whose call is
  Result-shaped at a handling `match` — withholds nothing. Waiting for it let
  `(Bytes.Empty) >= Decode("00ff")` past `compile check` and into that same
  emitter throw. A row and its `where` twin therefore report the
  same code and the same message: **TRULIC2117** over a governed scalar pair,
  **TRULIC2107** over a temporal one. `CalendarDuration >= CalendarDuration` is
  an error on both, and so is `s >= 5` over a `String`, whichever way it is
  written.

  **TRULIC2055 retires** (`UnsupportedComparisonOperator`). It was the row form
  of a question the two tables already answer, and a code stops existing when
  the second answer does. The number stays spare and is never reused; the
  diagnostic table and its snapshot are regenerated.

  **Three consequences of a row meaning what its `where` form means.** A row
  over a `Boolean`, `Uuid`, `Bytes` or `CalendarDuration` moves from an
  `Unverified` verdict, whose severity `trulic.json` can lower, to a
  non-overridable TRULIC2117 or TRULIC2107. That is the same answer the `where`
  spelling always gave, and it is the point: the language does not change its
  mind about a claim because of how the claim is written. A compound row such
  as `(n) >= 0.0 || (n) <= 0.0` becomes TRULIC2117 for the same reason, matching
  what the equality rule already said about `(1.0) == 1.0 || (1.0) == 2.0`.

  The one place the two spellings still differ is the subject. A row's subject
  takes the type its DECLARATION gives; a `where` clause calls the function and
  reads the callee's return type, which is not the success type for an `extern`
  or a `rejects`-bearing function. So a row over one of those is answered where
  its `where` twin is not — the row is the more complete reading, and #404's
  founding case is a `Bytes` ordering on an extern.

  **What the refusal does move is the types no rule answers for**: a shape, an
  entity, a list and a map. Such a proof reported `Unverified` and took the
  build down; it now reports `Refused` and warns. That is a severity the author
  can configure and a reason that is true, in place of an error whose message
  named no type.

  **The reason is `RefusedOperator` on every exit of the ordering path** — the
  sort the tier cannot order, the pair with no common sort, and the two timeline
  names that disagree. `EqualityInexpressible` is written for an equality
  position, and an ordering reaches none. A refused OPERAND is a different
  answer and keeps its own reason: the encoder encodes both operands before it
  reads the operator, and `>=` and `==` report such a row identically. The rule keys on what the OPERATOR
  asked for, so it does not run the other way: a decline that is neither an
  ordering nor an `==`, such as `DateTime` arithmetic, keeps the reason it had.
  `DateTime` ORDERING moves to `RefusedOperator` with the rest; its verdict and
  its severity are unchanged. Its message moves with every other type's: the
  tier said a type "carries no ordering", which reads as a claim about the
  LANGUAGE over a `String`, whose ordering §3.1.2 grants. It says what the TIER
  cannot state.

- **Text ordering has one implementation, and no machine's locale changes it**
  (#906, #907). A `verify` row's `<`, `<=`, `>` and `>=` lowered to
  `Comparer<T>.Default`, which for a string is `string.CompareTo` under the
  ambient culture: `("a") > "B"` passed on an ordinal machine and failed under
  `en-US`, so the tier that carries the evidence answered by the locale. The
  four ordering operators of a `verify` row, a constrained alias's `CompareTo`,
  a raw `String` comparison, a map's key order, a `.sort` key and a parsed
  map's key order now call `TrulicOrdering` in the runtime, the one place that
  knows how text orders. That seam is what let the unit move in one place; the
  entry below moves it to the code point. `OrderingSeamConvergenceTests` reads
  the emitters' own literals and the runtime's call edges, so a sixth site
  cannot order text on its own.
  `TrulicString`'s summary no longer promises a comparison it does not hold; it
  names the one that does. `Bytes` still has no order and stays refused
  (TRULIC2117).

- **A constrained alias over `String` compares against a bare literal** (#907).
  `code < "M"` for `code: Sku` emitted `(code.Value < "M")`, which the host
  compiler rejects (CS0019), because the collector that lowers text ordering
  read a declared alias type and declined. It now reads the `.Value` unwraps
  the code-gen rewriter has already made — one per alias hop, so an alias over
  an alias over `String` lowers as text too — and the pair the rewriter turns
  into text lowers as text. All four operators, at one hop and at two, run in
  `StringOrderingSeamE2ETests`. An alias against the same alias is untouched:
  that pair keeps the wrapper's own operators.

- **An `Option` arm's payload binding resolves** (#725). `Some(x)` parses to its
  own AST node rather than a call over `Some`, and the readers that answer "what
  does this arm bind" dispatched over call shapes only — so the binder was
  invisible to all of them. A block-bodied `Some(x) => { … x … }` arm reported
  `TRULIC2002` for a name the pattern plainly binds; a `Some(x)` shadowing a
  parameter emitted C# that could not compile (CS0136), the defect the shadow
  renamer exists to prevent. Five readers now carry the spelling;
  `BindingWalkConvergenceTests` crosses every arm-pattern form against the two
  in `ExpressionTypes` and against the shadow renamer, and the two in
  `UfcsRewriter` are pinned by
  `probes/874-an-option-payload-feeds-a-nested-match`.

- **An `Option` payload binder is typed from the subject's declared type**
  (#881, partial). The binder walk's scope records a declared type by NAME,
  and `TypeRef.Name` for `Option<T>` is `Option`, so a `Some(x)` payload had
  no derivable type there: the binder was dropped and the arm body analysed
  with `x` unbound, which every operand and slot rule read as "not governed".
  `Some(v) => v + 1` over an `Option<DateTime>` and `Some(v) => v` into an
  `Int32` slot from an `Option<Int64>` passed `compile check` and reached the
  author as CS0019 and CS0029; `Some(b) => a / b` over an `Option<Uuid>` did
  the same (#882). The walk now carries each root's declared `TypeRef`s beside
  the name-keyed scope (`BoundSite.Types`), peels one `Option` layer per
  `Some`, and every expression-level analyzer reads its sites through the
  `ExpressionRoot` overload that threads them. The three are refused as
  `TRULIC2107`, `TRULIC2115` and `TRULIC2117`. An alias over `Option<T>` and
  the variant re-rooting of an inner match over the payload remain open
  under #881, each still pinned by its probe.

- **A divisor's type is read where it is bound** (`TRULIC2053`). The zero rule
  declines a governed non-numeric divisor, because `check b != 0` over one is
  itself `TRULIC2116` and the program would have no legal repair. It read that
  type from the function's PARAMETER LIST, so a binder that rebound the name to
  a numeric payload was invisible: `Some(b) => a / b` over a `b: Uuid` parameter
  analysed cleanly, emitted, verified GREEN, and threw `DivideByZeroException`
  at run time. The type is now the one in force at the division, and a fact is
  no longer credited across a binder shadow — `check b != 0` on a parameter
  stopped satisfying the guard for an arm binder of the same name.

- **A guard written inside a match arm is read** (`TRULIC2053`). Flow facts are
  carried by the statement walk, and an arm body reached the analyzer as an
  evaluated child — so no guard written in an arm had ever been seen, and the
  rule demanded a remedy its own help text names while ignoring the one the
  author had written. An arm's `when` clause is now a fact for its body too.

### Changed

- **Diagnostic prose takes the article its type name wants.** ``an `Integer` ``
  rather than ``a `Integer` ``, across `TRULIC2107`, `TRULIC2111`, `TRULIC2115`
  and `TRULIC2116`. One owner answers it, enforced by a gate that refuses any
  other method in the compiler that chooses between "a" and "an".
- **`TRULIC2116` no longer offers a slot remedy.** An equality admits none of
  the numeric widenings a slot admits, so the shared remedy stated the
  containment backwards for the pairs a slot accepts and offered to widen a
  slot that is not there. The equality now has its own.

### Changed (breaking)

- **`String` orders by code point, not by UTF-16 code unit** (#896,
  [ADR-0032](docs/adr/0032-string-orders-by-code-point.md)). §3.1.2 promised
  code points and the runtime compared code units, so shipped code returned an
  order the language reference said it did not.
  `TrulicOrdering.CompareText` — the one function every emitted ordering
  reaches since #944 — now gives the lexicographic order of the two code-point
  sequences, the unit `.length` already counts. **This moves the order of
  `.sort` and `Map.keys` for a program that holds text above the Basic
  Multilingual Plane**, and `keys` order is documented output: `"😀"` (U+1F600)
  now sorts above `"￿"` (U+FFFF) and sorted below it before. A comparison of
  BMP-only text is unchanged, so nothing in `examples/`, `stdlib/` or
  `patterns/` moves. An unpaired surrogate is not a Unicode scalar value but is
  still a code point, so it orders by that — inside `D800`–`DFFF`, below every
  supplementary character — under the same rule, not an exception to it.
  `TextCodePointOrderTests` states the order as properties over a derived
  corpus of every short UTF-16 unit sequence, and
  `StringOrderingSeamE2ETests` runs one astral pair through `.sort`, a map's
  keys, a `verify` row and a raw `<`. One comparison costs up to 7.9× the
  host's, on a 512-character pair that shares all but its last character
  (`TextOrderingBenchmarks`); short pairs are within a few nanoseconds, and
  most of that is the ordering seam's generic dispatch rather than the unit.
  The figure is PER COMPARISON, and `.sort` and a `Map` build each spend
  O(n log n) of them, so it compounds over a large collection.
- **Arithmetic and ordering over a non-temporal governed scalar is a closed
  table** (#882, `TRULIC2117`). `Decimal / Uuid` passed `compile check` and
  reached the author as CS0019 naming `Guid`; `Boolean / Decimal` as CS0030;
  and `Uuid < Uuid` COMPILED, into an ordering the host defines over a `Guid`
  and the language never did. `ExpressionTypes.ClassifyScalarArithmetic` now
  owns the rest of the table beside the temporal one: the numeric scalars
  carry `+`, `-`, `*`, `/` and ordering across widths, a `String` carries `+`
  with a `String` and code-point ordering (§3.1.2), and every other governed
  name carries equality alone. Anything else is refused in Trulic vocabulary, and the
  binder no longer types a refused pair. A temporal operand, `String + T` and
  equality keep their own codes, so one fault keeps one cause.
  `ScalarArithmeticGridTests` crosses every non-temporal governed pair against
  every operator, and with `TemporalArithmeticGridTests` partitions the
  vocabulary.
- **Two `String` values order, and the emitted C# compiles.** §3.1.2 has
  promised an order over the text itself since #729; the emitter lowered
  `a < b` to the bare operator, which C# does not define over `string`, so a
  documented program failed to compile (#907). `StringOrdering` names the site,
  and the emitter lowers it through the ordering seam — the same comparator a
  constrained alias over `String` orders by, so the two spellings agree by
  construction rather than by coincidence. The unit that seam keeps is the code
  point, decided in #896 and recorded in the entry above.

- **`==` / `!=` take identical declared bases** (#789, `TRULIC2116`). The
  emitter lowers every equality through `TrulicEquality.AreEqual<T>`, and two
  operand types left `T` with no inference — so a mismatched pair analysed
  cleanly and reached the author as CS0411, naming a C# helper nothing in the
  source spells. Equality now admits identical declared bases only, after alias
  peel. §3.1's numeric widenings are a SLOT rule and do not apply here, so
  `Integer == Int64`, `Integer == Decimal` and `Int32 == Integer` are refused:
  widen into one typed slot or an annotated `let`, then compare.

  **A bare literal is not one of the two operands the rule reads.** It
  target-types against the other side exactly as it does at a slot, so
  `price == 0` over a `Decimal` and the `check n != 0` guard over an `Int32`
  divisor stay legal. A whole number spells any numeric base and a fractional
  one spells only `Decimal`.

  **What the break costs.** Cells leave `accepted` for
  `mismatched-scalar-equality` in three groups: verify-row equalities that used
  to analyse cleanly AND emit-compile, cells that used to reach the host as
  CS1503 / CS0030 / CS0411 and are now refused in Trulic vocabulary, and a bare
  `Decimal` literal against an `Int32`, `Int64` or `Integer` result, which
  leaves `literal-target-typed` because a fractional literal spells only
  `Decimal`. Every family's size is asserted, not described, by
  `OperandTypeGridTests.TheGrid_HasExactlyThesePerFamilyCounts`. Sibling
  aliases keep `TRULIC2093`, which says the sharper thing about them.

  **The zero rule moved with it.** A `check b != 0` guard over a governed
  non-numeric divisor is itself a mismatched equality, so `TRULIC2053` now
  declines such a divisor rather than demanding a guard no author can write;
  those cells move from `undefined-temporal-unguarded-division` to
  `undefined-temporal`, both sized by
  `TemporalArithmeticGridTests.TheGrid_HasExactlyTheseFamilyCounts`. Every one
  of those divisions is refused by the operand-pair rule anyway, so the change
  removes a second code rather than a check.

- **Contract Rejection Obligations fail the build** (#859, closes #797's
  acceptance criterion). `TRULIC3002` — a rejection kind a rule can produce with
  no `verify` row producing it — was a warning at all three sites that raise it:
  transitions, projections and functions. `compile check`, `compile verify` and
  `compile emit` all exited 0 and the undemonstrated contract shipped, while
  four documents said the build failed. It is now an error, and one of the two
  `TRULIC3xxx` codes `trulic.json` cannot override: an obligation a project
  config can switch off is a report, not a gate. `TRULIC3001`, whose required
  row COUNT scales with complexity (§6.6.2), stays overridable.

  **A module that declares a rejection kind and demonstrates none no longer
  builds.** Give each declared kind a row that produces it. Where the kind is
  genuinely unreachable — a conversion pinned to a zone with no daylight-saving
  transitions is the measured case — the contract cannot be dropped either,
  because the conversion carries the channel;
  `probes/860-a-conversion-in-a-zone-with-no-transitions/` holds that shape
  against #860. Taking the zone as an argument has neither problem.

  The severity is now asserted, at every site and through the exit code, which
  is what let this stand: the existing tests asserted only that a diagnostic
  with the code existed. §6.6.1 carries a `fails TRULIC3002` snippet the
  docs gate compiles and insists is still refused, so the claim is demonstrated
  rather than asserted.

- **A value of one built-in scalar in a slot declared as another is refused**
  (#835, `TRULIC2115`). A scalar slot asked no compatibility question at all, so
  an unaccepted pair reached the host compiler as `CS0029`, `CS1503` or
  `CS0266`, each naming a C# type the source never spelled — 8,440 of
  `OperandTypeGridTests`' 11,475 cells. One pair reached no diagnostic: a
  `DateTime` in an `Instant` slot COMPILED, because the host defines an implicit
  `DateTime`-to-`DateTimeOffset` conversion that reads `TimeZoneInfo.Local`, so
  the value silently gained the machine's offset and its ticks moved. Carry an
  `Instant` and project it with `.in(zone)`; the upward conversion
  `DateTime.at(Zone)` is #797, below. #831 took `DateTime` off the SMT `IntSort` family
  for the same reason, and this is the analyzer half of it. A slot takes its own
  type or a wider number — `Int32` into `Int64`/`Integer`/`Decimal`, and
  `Int64`/`Integer` into each other and into `Decimal` — and nothing else.
  `Integer` does not fit an `Int32` slot: narrowing is never implicit. The rule
  reads the type the EMITTER gives a value, which is the binder's answer
  everywhere but one: an unannotated `let` lowers to `var`, so `let n = 1` is a
  C# `int` and fills an `Int32` slot exactly as the constant does. The rule
  answers only where BOTH sides ARE a built-in scalar; a bare constant
  target-types and is not judged, and an alias-typed slot, a generic, a
  collection and an arithmetic value all decline. A branch merge is NOT covered
  — it is typed by the host's common-type rule rather than by a declaration —
  so `Instant`/`DateTime` merged in one if-expression still invents a zone.

- **Arithmetic over `Date`, `Time` and `DateTime` is refused** (#793,
  `TRULIC2107`). The refusal covered `Instant` and `Duration` only, so the three
  civil names reached the host: `Date - Date` and `Date + Integer` as `CS0019`,
  `-Date` as `CS0023`. `Time - Time` and `DateTime - DateTime` reached NOTHING —
  `TimeOnly - TimeOnly` and `System.DateTime - System.DateTime` each yield a
  `TimeSpan`, so those two subtractions compiled and handed back a value of a
  type §3.1 never named. Ordering two values of ONE civil name stays legal and
  is now a defined row. Write `a.daysUntil(b)` for a day count, subtract two
  `Instant` values for a window, and use a `CalendarDuration` for month and day
  arithmetic (#798). Each remedy names the types the author WROTE: a single
  catch-all arm told the author of `Time + Integer` to "count days between two
  `Date` values with `daysUntil`, and write a `CalendarDuration`", which is
  false of that program three ways over. Where the language defines no row —
  shifting a label, or reaching the timeline from a `Date` or a `Time` — the
  remedy says so instead of naming a spelling that does not exist. A `DateTime`
  reaches the timeline with `.at(zone)` since #797, and its remedy names it.

- **A transition `with` update whose value type does not match its field is
  refused** (#710, `TRULIC2115`). It was pinned as a known gap —
  `TransitionFieldPathTests` asserted the host's `CS0029` — because nothing
  compared a `with` value against the field it writes, so a `String` parameter
  went into an `Integer` field with analysis clean. A `with` update is a
  declared scalar slot like any other, so the slot rule retires that pin.

- **A `Date`, `Time` or `Uuid` literal whose text names no value is refused**
  (#854, `TRULIC2114`). Those three lowered to `DateOnly.Parse`, `TimeOnly.Parse`
  and `new Guid(...)`, so `"abc"` at one of their slots compiled and then threw
  out of a function declaring no rejection. The check is deliberately a little
  wider than the parse the emitted code runs — the compiler targets
  netstandard2.0, where `DateOnly` and `TimeOnly` do not exist — so it never
  refuses a text the boundary accepts, and a few texts that name a moment but
  not a bare day still reach the host parse.

- **A `proof` or `conjecture` row's inputs are type-checked** (from #853). The
  row-input walk read `verify` blocks alone, and a claim row is never emitted, so
  a text naming no value of its slot reached neither the analyzer nor Roslyn. The
  dangerous case is the text that parses LENIENTLY: the emitted instant parse
  carries `AssumeUniversal`, so a bare date `"2026-06-11"` in an `Instant` slot
  yielded a number, inventing the midnight and the `Z` nobody wrote.

- **A numeric narrowing on the `proof` surface is refused at `compile check`**
  (#839). `/` is unconditionally `Decimal`, so `(n / 1)` over an `Integer`
  parameter is a `Decimal`-valued expression, and a row's implicit input tuple
  binds positionally into that parameter's slot. On a `verify` row the row is
  lowered and Roslyn refuses it; a `proof` or `conjecture` row lowers to no host
  code at all, so nothing type-checked either of them. On the `proof` surface
  the narrowing then reached the SMT encoder, where it erased every overflow
  obligation the slot carried (#838). A `conjecture` never reaches the encoder —
  `ProofConjectureDispatcher` routes it to `ConjectureSampler` — so there the
  cost is that the row was interpreted untyped.
  `NumericNarrowingAnalyzer` now reports `TRULIC2076` on every specification
  surface: a `verify`, `proof` or `conjecture` row's input tuple, and a call
  argument bound to an integer parameter anywhere in a row body or a `where`
  filter. It reaches them by riding `ExpressionRootEnumerator` — the owner of
  "every expression a module carries" — instead of naming the surfaces, so a
  future one is inherited rather than hand-added. A claim's rows and `where`
  filter are read in the scope **its own tier discharges it in**, and the two
  tiers differ. A `proof` is read in the enclosing function's scope — every
  parameter, with the `forall` bindings over the top, which is the scope
  `SmtEncoder` builds — so a `match` whose subject the row quantified, inherited
  or never quantified at all types the same way, and `compile check` does not
  depend on how the quantifier was written. A `conjecture` is sampled within
  each binding's domain, so a parameter it never quantified has no domain to
  draw from and is reported `unbound` at discharge; its rows are read in the
  bindings' scope alone rather than typed against a name the sampler cannot
  bind. The encoder's own refusal
  stays underneath as the ADR-0009 backstop: tools that run no `compile check`
  reach it directly, and the two tiers are incomparable — a `Decimal` binding
  in an `Integer` slot carries no division and only the encoder refuses it.
  The suggested fix is position-dependent across three tiers. Decorated
  division fixes an executable slot. A `proof` is SMT-discharged and that tier
  refuses every `rounded` operator, so the remedy there is the input at the
  slot's declared type, a downgrade to `conjecture`, or concrete `verify` rows.
  A `conjecture` is not SMT-discharged at all — `ProofConjectureDispatcher`
  routes it to the sampler, whose interpreter cannot evaluate a decorated
  division — so its remedy names neither the solver nor a downgrade to the kind
  the author already wrote. The message also names the slot that required the
  value: a row's tuple binds positionally, so the author never wrote the call
  the requirement comes from.
  A call head is a spelling, not a call, and the language resolves it
  ([ADR-0030](docs/adr/0030-a-call-head-is-a-spelling-not-a-call.md)): the same
  syntax writes a function call, a variant construction, an error form, a record
  construction and a pattern destructuring, so each door asks which declaration
  the spelling names rather than testing the node — and, crucially, does not
  treat a shared spelling as an ambiguity to decline on.
  A slot's declared type is a bare NAME written in the module that declared it,
  so every door that reads one asks whether that name still means the same
  declaration in the consuming module — and asks it per SLOT. A library
  `Sink(a: Integer, b: Count)` over `type Count: Decimal`, called from a module
  with its own `type Count: Integer`, keeps the check on `a`; only `b` declines.
  The record door asks the same question, through the same owner as the two
  payload doors, so a consumer's unrelated `type Count: Integer` no longer
  retypes an imported shape's field and refuses a construction the host
  compiles. The owner reaches that question as a SPELLING, so a module-qualified
  one resolves through the import bindings rather than through a bare-name
  matcher, and a spelling that resolves to nothing declines instead of answering
  "the same declaration" unread.
  Which slot each row input binds into is now owned once, by
  `Analysis/Binding/RowInputSlots`, against `ManifestEmitter.BuildFunctionCall`
  as the authority: a named capability input does not advance the parameter
  index, and a transition row's synthesized head is receiver-first over the
  ENTRY's parameters rather than a call of any function. Two entries may share
  a name and nothing reports it, so the entry a row names is resolved as
  "exactly one claimant, or decline" — the rule the type checker already
  reached independently, now owned once. What a contextual capability's slot
  holds is owned once too, by `Analysis/Capabilities`: the row-slot owner and
  `ManifestEmitter` had stated it separately and disagreed about the type
  (`Instant`, which is what the emitted `DateTimeOffset` parameter is the
  mapping of, against `DateTime`), about which label casings they matched, and
  about what to do with a name neither declares. The casing half was a defect
  and is listed under Fixed; so is the refusal the type half rests on, which
  reached one of the four ways a row supplies a capability. With every form
  refused, the type half is a form correction: the emitted argument now parses
  into the parameter's own `DateTimeOffset` rather than into a `System.DateTime`
  converted to one, and for every literal the slot still admits the two denote
  the same instant in every time zone. The positional alignment behind that
  correction has one owner too — `RowInputSlots` answers which slot a positional
  input binds into, and `ManifestEmitter` target-types the argument from that
  answer rather than from its own copy of the arithmetic.
  `CapabilityVocabularyAgreementTests` crosses the supply form with every
  surface that declares a capability, and `manifest-capabilities.txt` pins the
  emitted argument for both forms, which nothing did before.
  The closed decision itself is dogfooded: `Analysis/CapabilityPolicy.trulic`
  holds the declared set, the case-insensitive spelling match and the slot type,
  compiled into `Trulic.Compiler` through the stage-0 snapshot (ADR-0018), with
  `Analysis/Capabilities.cs` reduced to the seam that turns the policy's empty
  name into a null decline and a type name into a `TypeRef`. The C#-vocabulary
  tables stay where the ABI is written — the emitted parameter type, the run
  context's forwarded expression, the hover doc — and every one of them is now
  crossed with the DECLARED set, so a capability added to the policy fails the
  gate until each seam carries it.
- **BREAKING: the time types reach the `IntSort` family, so timeline arithmetic
  is PROVABLE** (#796, #807, ADR-0029). A rule whose body subtracted two
  instants ran, and it could not carry a `proof` block at all. The encoder had
  no arithmetic for an uninterpreted sort, so the obligation reported
  `TRULIC3007` and the build failed.
  **`Instant`, `Duration`, `Date` and `Time` now encode as whole numbers.**
  `Instant` counts ticks from the 1970 epoch. `Duration` counts ticks.
  `Date` counts days from the epoch day, and `Time` counts ticks from midnight.
  `CalendarDuration` and `Zone` stay uninterpreted, because month work and zone
  work are not linear integer arithmetic.
  **`DateTime` stays uninterpreted too, and that is deliberate.** A `DateTime`
  counts ticks like an `Instant`, so an earlier revision gave it a row. C#
  converts a `System.DateTime` to a `DateTimeOffset` implicitly, and that
  conversion reads `TimeZoneInfo.Local`: it shifts the ticks by the machine
  offset, and it throws at the top of the range. So the two names never shared
  one tick line. Arithmetic and ordering over a `DateTime` now refuse, and each
  reason names the type rather than a Z3 sort. Equality still discharges: two
  `System.DateTime` values compare with `Equals`, and no offset conversion runs.
  **The host range of a timeline type is read on BOTH sides of the discharge.**
  It restricts the quantified domain, so a difference of two dates cannot
  overflow and a claim true of every `Date` does not fail on a day number the
  type excludes. The footing is the host type's representation: no `DateOnly`,
  `TimeOnly`, `System.DateTime` or `DateTimeOffset` value lies outside the
  range, and every emitted member normalises an `Instant` parameter with
  `ToUniversalTime()` on entry (ADR-0022). A timeline FIELD carries the range
  as a domain axiom, because a field read is a projection rather than a
  quantified input. The SLOT a `proof` row fills owns the host range. A row
  that writes an `Instant` into an `Integer` position is REFUSED, and so is a
  comparison between two different host ranges. A `proof` row is never emitted,
  so Roslyn does not type-check it the way it checks a `verify` row.
  The range is also what a timeline RESULT is checked against, so an unbounded
  `Instant + Duration` refuses instead of promising defect-freedom. An
  `Instant` holds about 34 times less than an `Int64`, and `checked` does not
  reach `DateTimeOffset` addition. The timeline travels with the encoded term,
  so an instant reaching the operator through an `if`, or through a callee
  whose body is an `if`, is checked against the same range as a direct one. An
  `if` whose branches have NO common sort refuses, and names both types. Two
  arithmetic branches always have one, so an `Integer` beside a `Decimal` still
  discharges — both coercions are exact.
  `Instant - Instant` keeps the whole `Int64` range, because a `Duration`
  really does span it. The refusal hint names the timeline, not `Int64`.
  A `proof` over `at.in(zone)` refuses, and the reason names the zone table
  rather than a Z3 sort.
  **`Date.daysUntil(Date)` counts calendar days.** It is total and exact. It is
  negative when the argument is the earlier day. The proof tier discharges
  it. A call-spelled time member on a receiver the table has no row for is
  `TRULIC2111`. A wrong argument count is `TRULIC2112`. An argument of the
  wrong type is the new **`TRULIC2113`**. `TRULIC2111` and `TRULIC2112` now
  answer for every call-spelled time member rather than for `.in` alone.
  **`Duration * Integer` is defined, in both operand orders.** #788 refused it
  because C# converts a `long` to a `double` without a cast, and
  `TimeSpan` defines `operator *(TimeSpan, double)`. The lowering multiplies
  TICKS under a checked multiply instead. The product keeps every tick past
  2^53, and an overflow throws. `Duration / Integer` stays refused: dividing a
  window needs a rounding rule the language does not define.
  **A whole-number division is exact at the proof tier** (#807). The refusal
  predicate read no operand type. So an `Integer` rounded division was refused
  for a reason naming the Decimal→Real encoding, which is false there.
  `n / k rounded Floor to 0` over a whole number by a positive whole literal now
  encodes to Z3's `Int` division and discharges. The remainder is
  `n - (n / k rounded Floor to 0) * k`, which discharges through the same
  encoding; there is still no `%` token. Every other mode still refuses. So
  does every other scale, and every `Decimal` rounded division. Each one states
  a reason true of it.
  **A `Duration` rule gains mutation coverage.** The generator excluded every
  window from an arithmetic swap. The exclusion is retired. The swap now asks
  the temporal table whether both operators denote one type.
  `Duration + Duration` and `Instant + Duration` yield variants.
  `Instant - Instant` correctly does not.
  Two binder fixes ride with it. A `forall` binding with no written type now
  inherits the enclosing function's parameter type. That stops `.in(zone)`
  inside a `proof` row reporting a false `TRULIC2111`. An `==` now asks the
  declared-equality policy for the operands' TYPE NAME. It read the SORT
  before, so a declared `union Duration` borrowed Z3's `=`. It refuses again.
  The type name reaches a top-level `==` and a proof row as well as a field.

- **BREAKING: `Zone`, `DayOfWeek` and the civil components** (#795, ADR-0029).
  A rule could not read a calendar. The host computed "is this Sunday after
  02:00 in Stockholm" and passed the answer in. The rule now states the
  question.
  **`Zone` is a new built-in scalar.** It mirrors `Locale` in intent: the caller
  names the value, and the machine never supplies it. It does not mirror its
  shape — Unicode closes the locale set, nothing closes the zone set, so no
  `match` is written over a zone. Three constructors carry the surface.
  `Zone.Utc` and `Zone.FixedOffset(hours, minutes)` are total and read no
  bundled data. `Zone.Of("Europe/Stockholm")` takes a string literal, checked
  against the bundled release at compile time as the new **`TRULIC2110`**.
  **`at.in(zone)` projects an `Instant` onto a zoneless `DateTime`**, and it is
  total. The components then hang off `Date`, `Time` and `DateTime`, because
  those types carry no zone and need none: `Date` gains `.Year`, `.Month`,
  `.Day`, `.DayOfWeek`, `.DayOfYear`, `.startOfMonth`, `.endOfMonth` and
  `.daysInMonth`; `Time` gains `.Hour`, `.Minute` and `.Second`; `DateTime`
  gains `.Date`, `.Time` and `.startOfDay`. So a rule names its zone one time
  rather than one time for each component. `.in` on a zoneless receiver is the
  new **`TRULIC2111`**, and `.in` with the wrong number of arguments is the new
  **`TRULIC2112`**.
  **The `Zone` surface is closed on the `Zone.` spelling.** Those three
  constructors, plus `.text`, are all a module may write there. Every other
  member on that spelling is `TRULIC2110`. A second segment past the rendering
  is `TRULIC2110` on the `Zone.<value>` path spelling. The emitter lowers the
  last segment of such a path alone. A constructor call keeps its receiver, so
  `Zone.Of("UTC").text.length` is legal. `Zone` is a built-in type name, so no
  other diagnostic reports a member of it. The runtime type carries public
  members that exist only for emitted code. A path rooted on a VALUE named
  `Zone` is `TRULIC2110` too. The emitted head reads the built-in there, so the
  binding is never read. A `Zone`-typed value receiver is another route, and
  the gate does not see it. `z.Id` on a parameter `z: Zone` reaches the
  bundled-release identifier. That route is #739, and it stays open. A `shape`,
  `entity`, `union`, `error` or `type` of the name takes it over. A `trait` or
  a `tag` does not. Each lands in the host under another name. That answer
  reads the module's own declarations and every direct import. An IMPORTED type
  of the name analyses clean and then fails the host compiler. `Locale`,
  `ExternFault` and `DayOfWeek` did that already at the base release. `Zone` is
  the only name this tier adds to that set, and reserving a built-in name adds
  one. `Locale` paid the same one-off cost at #729. That is #653's family. #812 tracks
  this arm, and `probes/653-imported-shape-named-zone` records it. A partial close
  would make an imported `shape Zone` legal while an imported `shape Boolean`
  stays broken. #653's scalar-ABI half needs its own tier. There the built-in
  maps to `bool`, `string` or `DateOnly`, and the user's shape is ignored
  entirely.
  **`DayOfWeek` is a new built-in closed union** of seven variants, laid out
  like `Locale` in `Trulic.Runtime`. It emits as `Trulic.Runtime.DayOfWeek`,
  because `System` carries a type of that name. A `trait` or a `tag` of this
  name does not take it over either. The declaration rule above holds for both
  names.
  **`in` becomes a member name.** The keyword already lexed, and no parser rule
  read it. The language server now colours every keyword a member position
  accepts as a member rather than as a keyword, which also corrects `.map`,
  `.exists` and `.forall`.
  **`Trulic.Runtime` ships IANA release 2025b and reads no host zone data.**
  Every identifier the release defines exists, and that includes the `backward`
  aliases — `Zone.Of("US/Eastern")` and `Zone.Of("Asia/Calcutta")` both compile.
  The whole set is pinned as a test golden at
  `src/Trulic.Compiler.Tests/Runtime/zone-identifiers.txt`. The host reads zone
  rules from the operating system and names zones differently on each platform.
  So two machines disagree while both rules stay `pure`. Purity closes the
  ambient-zone hole. It does not close the data-version hole.
  `System.TimeZoneInfo` therefore joins the purity denylist. The release
  version is recorded in the emitted verification manifest. It is also recorded
  in the `proof-status.json` sidecar, whose schema is now committed at
  `docs/spec/proof-status.schema.json`. So a discharged proof names the data
  behind it.
  **`.text` on an `InvalidStateError` now prints `InvalidState`.** It printed
  `InvalidState { }`. The rendering rule now reads a MARKER on the built-in
  unions rather than a list of type names. The list had missed the third one.
  The same rule serves every runtime rendering that routes through
  `InvariantFormat`. So a captured verify trace that holds an
  `InvalidStateError` changes text for a program that did not change.
  **An `extern` that promotes a zone-less `System.DateTime` to a
  `DateTimeOffset` is now `TRULIC3011`.** Both spellings are refused. One is
  the explicit `new DateTimeOffset(dt)`. The other is the implicit conversion
  the host compiler inserts at an argument, a return or an assignment. The
  promotion takes the offset from the machine's zone, so it passed the gate and
  returned a machine-dependent answer. State the offset, or take the value as a
  capability.
  **§10.5 `BusinessCalendar` is removed.** ADR-0029 withdrew it: holidays are
  domain data, and a host supplies a holiday calendar as a `List`.
  Of the three #783 rules #795 names, `WeeklyDeletionWindowRule` ports in
  substance and is committed as
  `probes/795-zone-projection-across-a-transition/`. The other two are not
  ported here: both also need month arithmetic, which arrives in #796.

- **BREAKING: the time type set is `Instant`, `Date`, `Time`, `DateTime` and
  `Duration`** (#794, ADR-0029). `DateTime` named one exact point in time, and
  the name said it carried a date. Every reader had to learn that it did not.
  So the type set is replaced rather than patched.
  **`Instant` now names the point on the universal timeline.** It keeps the
  `System.DateTimeOffset` host mapping, and it keeps every ADR-0022 ingress
  rule. **`DateTime` now names a `Date` and a `Time` with no zone.** It maps to
  `System.DateTime` with `Kind.Unspecified`. **`ZonedDate` is withdrawn.** No
  program could ever write that name. So this removes a promise the language
  did not keep. Rename every `DateTime` that means a point in time to
  `Instant`. The usage guide carries a migration table.
  **`MissingTimeZone` narrows to `Instant`.** A zoneless `DateTime` field
  ACCEPTS the host `Kind.Unspecified` value an `Instant` field refuses, and it
  stores the value with `Kind.Unspecified`. It refuses a text or a
  `System.DateTimeOffset` that states a zone. Keeping either would drop an
  offset the host stated. The parse-result contract moves to 0.4.
  **Every time type gains a literal spelling.**
  `Instant("2026-01-01T00:00:00Z")`, `Date("2026-01-01")`, `Time("09:30:00")`,
  `DateTime("2026-01-01T09:30")` and `Duration("P180D")`. Each matches what
  `.text` prints, so the text a value renders to is the text that spells it
  back. Each used to emit a call to a
  name nothing declares (#677). A `DateTime` literal that states a zone is the
  new **`TRULIC2109`**.
  **`TRULIC2107` names `Instant`** in its message and in its remedies.
  **A string literal now target-types as a comparison operand.**
  `window >= "180.00:00:00"` over a `Duration` reads the literal as a
  `Duration`. `x >= 1` over a `Decimal` reads `1` as a number the same way. The
  literal already target-typed in a `verify` row, a shape field, an `example`
  and a call argument. Only the binary operand missed. The refusal it produced
  described a mixup the author never wrote. A genuine mixup —
  `Instant >= Duration` — still reports `TRULIC2107`.
  A literal PATTERN over a time type stays refused. A C# `case` label needs a
  compile-time constant, and none of these host types has one. So §7 keeps its
  CS9135 row. `probes/794-time-literal-in-pattern-position/` holds the
  measurement.

- **BREAKING: a `DateTime` literal must carry its own offset, and a `String`
  concatenates only with a `String`** (#724, ADR-0022). The emit-time half of
  the same rule: the offset comes from the value, never from the machine.
  A `DateTime` literal lowered to `DateTimeOffset.Parse`, whose
  `DateTimeStyles` default reads the **machine's** zone for offset-less text. A
  literal in a `verify` row or an `example` therefore denoted a different
  instant on a different machine — the tool that promises a machine-independent
  answer producing a machine-dependent one. An offset-less literal is now
  **`TRULIC2105`**, matched against the same closed ISO 8601 format set the
  boundary parser matches, so a text a host may pass in is a text an author may
  write down. Nothing committed changes: every `DateTime` literal in
  `examples/`, `probes/`, `stdlib/` and `docs/` already carries `Z`.
  `String + DateTime` type-checked and emitted `checked(a + b)`, which C#
  resolves to an implicit host `ToString()` under the **ambient culture**. One
  instant rendered seven ways across seven cultures, in three different
  calendars, so a `pure` function was machine-dependent on the offset AND on
  the culture — the culture axis #471 closed, reached by a path that issue
  never covered. `String + T` for any `T` that is not a `String` is now
  **`TRULIC2106`**. The rule is over the mechanism, not over the
  culture-sensitive types: an implicit rendering picks a format the domain
  never chose, so `Boolean`, `Uuid` and `Bytes` are refused too. A `String`
  concatenated with a `String`, or with a constrained alias over one, is
  unchanged. **This refuses programs that compile today** and leaves no way to
  render a value as text inside the domain — but there was no
  machine-independent way to do it either, so nothing correct is lost.
  Formatting belongs at the host boundary, with presentation.
  Every public member a Trulic emitter generates now normalizes a
  `DateTimeOffset` input to UTC — `shape` / `entity` constructors and their
  properties (so a `with` expression and an object initializer normalize as
  well as the constructor), union variant factories, alias conversions,
  function parameters, `Moment` capability parameters, and transition entry
  methods. A host that stored `+02:00` through a generated constructor now
  reads back the same instant at offset zero. Two limits are stated in §3.1: a
  `Kind.Unspecified` host `System.DateTime` is the analyzer's to refuse, and an
  instant reached only through a type parameter is not normalized.
  A text with a date and **no time of day** — `2026-06-11` — now reports
  `InvalidFormat` rather than `MissingTimeZone`, at the boundary and in a
  literal alike. `MissingTimeZone` promises a remedy that works, and this one
  did not: `2026-06-11Z` matches no accepted format, so a host adding the zone
  the code asked for met a second refusal. It is also the rule already applied
  to `2026-06-11+02:00` — a text with no time of day names a day rather than a
  moment. Both directions are pinned, including that supplying the zone to any
  `MissingTimeZone` text is accepted.
  The refusal has an explicit replacement: **`value.text`**, a new built-in
  projection to `String`, available on every value with no import — beside
  `.length`, and for the same reason. It renders from the value alone, with no
  ambient culture and no ambient time zone, and for every type with a Trulic
  literal spelling it produces that spelling, so `.text` output parses back to
  the same value through the boundary parser. An instant renders ISO 8601 at
  offset zero; a `Boolean` renders `true`/`false`, Trulic's spelling rather than
  the host's `True`. **This adds to the Runtime ABI**: `Trulic.Runtime.TrulicText`
  is a new public type, because the projection is emitted into host code and
  must be callable there.
  Both refusals are soundness floors: no `trulic.json` key lowers either,
  because a severity knob would change the instant a verified rule computes.
  `docs/parse-codes.md` and `ParserEmitter.StandardCodes` were kept in step by
  hand; a correspondence test now derives one side from the code and the other
  from the document.

- **BREAKING: a boundary `DateTime` must carry its own offset** (#724). The
  offset comes from the value, never from the machine.
  The generated parser accepted a host `System.DateTime` through C#'s implicit
  conversion, which supplies the missing offset from the machine's local time
  zone. The same input therefore produced a different UTC instant on a
  different machine, with no diagnostic and no parse error, and a rule such as
  `now >= ActivatedAt + 30.days` flipped at the day boundary between a CI
  runner and a developer laptop. `default(DateTime)` was worse: a positive
  local offset moved `0001-01-01` below `DateTime.MinValue`, so the conversion
  threw `ArgumentOutOfRangeException` straight out of `ParseResult`, which
  promises a failure result and not an exception.
  A `System.DateTimeOffset` is now accepted at any offset and normalized to
  UTC. A `System.DateTime` is accepted only with `Kind.Utc`. A text is accepted
  only when it matches a closed set of ISO 8601 formats that each carry a zone,
  and is normalized to UTC. A value whose only missing part is the zone is
  refused with the new structural parse code **`MissingTimeZone`**, which is a
  soundness floor: no `trulic.json` key lowers it. Text outside the ISO 8601
  set is refused as `InvalidFormat` even where a lenient parser could read it —
  an RFC 1123 date and a fraction finer than 100 ns are the likely cases.
  **This rejects input that parsed before.** EF Core, Dapper, and
  `System.Text.Json` all hand back `Kind.Unspecified`, so a host reading a UTC
  column into a `System.DateTime` needs one call to
  `DateTime.SpecifyKind(value, DateTimeKind.Utc)` at that seam. The seam that
  dropped the zone is the defect; the refusal names it on the first test run,
  where repairing it would have made every value from that seam look correct.
  `default(DateTime)` is refused rather than thrown on, so the crash closes as
  a consequence of the rule.
  A `Date` or a `Time` field is unchanged in what it accepts — a
  `System.DateTime` is still legal under every `Kind`, because reading a date
  or time part applies no offset — and corrected in what it reads: a
  `System.DateTimeOffset` now yields its **UTC** date or time, so
  `2026-06-11T23:30:00-05:00` is the date `2026-06-12`, not `2026-06-11`.
  CI now re-runs the emit-and-execute suite under `TZ=UTC`,
  `TZ=Pacific/Kiritimati` (+14) and `TZ=Pacific/Midway` (-11) as a matrix axis,
  so every present and future date test crosses the three zones. `+14` is the
  offset that made `default(DateTime)` underflow.

- **`Bytes` compares by content inside every declared type** (ADR-0020).
  `Bytes` lowers to `byte[]`, whose host equality is reference identity, so
  every emitted composite that carried one inherited that hole — a shape
  field, an entity identity field, a
  union variant payload, an alias wrapper, and the runtime `List` / `Map` /
  `Option` / `Result`. §3.7.5 promised that a composite compares each field by
  that field's declared equality; for `Bytes` it silently did not.
  Value equality now lives in the emitted type rather than at each comparison
  site: every emitted record compares and hashes its members through
  `Trulic.Runtime.TrulicEquality`, so a `Bytes` nested under a list under a
  shape under a variant compares by content without any caller knowing it is
  there.
  **This changes programs that compile today.** Two values of a declared type
  carrying equal byte content are now equal. That holds in `==`, in `check`
  predicates and in `match` comparisons. `GetHashCode` changes with equality,
  so a host keying a collection by such a value sees different bucketing. Comparing two BARE `Bytes` operands answers by content too
  (#723). `ExpressionEmitter` routes `==` through the same helper, so a
  comparison reaching no record applies declared equality. The same change
  closes a bare type parameter's hole (#738). C# gives one no `==` at all, and
  the emitted code did not compile.
  `List.contains` also follows the element's declared equality now — it used
  the host default comparer, so it missed a byte string the list held.
  Three comparison sites that failed CORRECT programs now pass: `emits` over a
  `Bytes` event field, `==` against a shape carrying one, and an `is { }` field
  expectation over one.
  A failing row also renders a `Bytes` as hex rather than as its type name,
  which previously made a failure report an actual and an expected that read
  the same.
  A gate now pins the rule it was missing. `DeclaredEqualityGateTests` derives
  every built-in type name from the symbol table's own sets. It then asserts
  that two values of equal content compare equal when the emitted program
  runs. No cell is baselined.
  A `rejects` row is NOT reached: one supplying a payload still passes
  unconditionally (#589), because comparing that payload needs an expectation
  classifier this change does not include.

### Added

- **`Duration` is a real value type** (part of #675). It emits as `TimeSpan`,
  so `pure Cutoff(now: DateTime, inactivity: Duration): DateTime` compiles —
  before this it analysed clean and failed at emit with **CS0246**, and a policy
  constant such as "180 days of inactivity" had to live in the host. A
  `Duration` literal is a string in either of two spellings, and a leading `P`
  decides which: an **ISO 8601** duration (`"P180D"`, `"PT1H30M"`, `"P1DT2H"`)
  or **.NET `TimeSpan`** text (`"180.00:00:00"`, `"01:30:00"`). `"P1Y"` and
  `"P1M"` are **`TRULIC2108`** — a month is 28 to 31 days depending on where it
  starts, so no `TimeSpan` denotes one — and so is a text with no `:`, because
  `TimeSpan.Parse("5")` reads five as five DAYS. The accepted set is one method
  the compiler and the generated boundary parser both call, so a text a host may
  pass in is a text an author may write down; at the boundary a `Duration` also
  takes a host `System.TimeSpan`, and anything else is `InvalidFormat`.
  **Six arithmetic combinations** are defined: `DateTime ± Duration` yields a
  `DateTime`, `Duration ± Duration` a `Duration`, `DateTime - DateTime` the
  `Duration` between them, and two `Duration` values order. Everything else over
  a `DateTime` or a `Duration` is **`TRULIC2107`**. That refusal removes a
  silent wrong answer rather than a capability: `Duration * Integer` COMPILED,
  because C# converts the `long` to a `double` implicitly and `TimeSpan` defines
  `operator *(TimeSpan, double)`, so a window was scaled through a conversion the
  domain never stated. The rest reached the author as a raw CS0019 naming a C#
  type the source does not spell. Temporal arithmetic is **guarded**, like the
  integer types: an overflow throws and never wraps. `Duration` is now an
  `Opaque` match subject beside `Date` and `Time`, and `.text` renders it in the
  .NET spelling, which parses back to the same value. Proof discharge over a
  `Duration` is deferred (#782): a rule over a window verifies by execution, and
  the SMT tier declines it.

- **A group-and-rank rule is expressible, and a proof about a truncated list
  discharges** (#729, #637, ADR-0026, ADR-0027, ADR-0028). #729 measured a whole
  rule class out of reach because three language gaps combined; each was
  reachable alone, the class was not. The language surface adds **`take`,
  `drop` and `reverse`** on `List`, **map literals** (`Map<K, V> { "a": 1 }`)
  with **`keys`** and **`values`**, and **`toLower` / `toUpper`** under an
  explicit locale. `take` and `drop` are **total and clamping** — a count past
  the end is not an error — and lower to runtime extensions rather than LINQ
  `Take`/`Skip`, which count in `int` while a Trulic `Integer` emits as `long`.
  `keys` and `values` promise ascending key order, so a rule that ranks is
  deterministic. **Case mapping is not case folding**: it does not merge `ß`
  with `ss`, and the locale is an **argument, never ambient** — `Locale` is a
  built-in union (`Invariant`, `Turkic`, `Lithuanian`), the first built-in union
  constructed from Trulic source. `examples/GroupAndRank.trulic` carries the
  ported rule with 15 `verify` rows, executed by the E2E sweep. The parenless
  spelling of **every** zero-argument intrinsic now lowers; only `length` and
  `text` had a property-form case before, so `xs.reverse` passed `compile check`
  and then failed at Roslyn.
  **`List` now encodes as a Z3 sequence sort** rather than a per-name
  uninterpreted sort, so `length`, `take` and `drop` **discharge** instead of
  reporting undischarged. What Z3 cannot model **refuses** rather than falling
  through: `reverse`, `keys`, `values`, `toLower` and `toUpper` come back
  `Refused`, which warns, where the unknown path would have failed the build on
  a correct program. A member reached as a call and the same member reached as a
  projection read one refusal table, because while only the call form refused
  the parenless form fell through to an uninterpreted projection and the solver
  answered a claim the encoder never modelled. **Equality at a sequence stays
  `Inexpressible`**: Z3's sequence `=` is structural, §3.7.5 declared equality
  over a `List` is not defined, and the element sort is opaque and shared — so
  the sort change cannot relate two lists whatever they hold. One consequence is
  worth knowing before meeting it: `seq.len` is unbounded, so **arithmetic on a
  length** meets ADR-0009's Int64-range obligation and refuses until the proof
  bounds it with a `where` clause or a `check` precondition. Comparing two
  lengths is unaffected.

- **`verify` rows appear in Test Explorer, `dotnet test`, and Rider** (#726,
  ADR-0023, ADR-0024, ADR-0025). The new **`Trulic.Testing`** package is a
  Microsoft.Testing.Platform test framework. Every `verify` row of a referenced
  domain assembly becomes one navigable test node, and the node carries the
  `.trulic` file, line and column as a first-class property. The adopter's
  project holds one `PackageReference` and no source file: the package's
  MSBuild targets turn it into a test application and generate the entry point.
  A row's identity is `{TargetFunction}:{Name}`, which is module-qualified and
  never folds in the Logic Hash, so a row keeps its history across a logic
  edit. The four-state model maps onto the platform without loss —
  `Unverified` reports as `Error`, not as a broken assertion — and the mapping
  is the verified `TestNodeOutcome` of `VerificationPolicy.trulic`. A session
  that finds no manifest **fails**: a run with no rows in it must never look
  like a passing run. A CI gate diffs the framework's rows against
  `trulic compile verify` over the same corpus, on name, state, file, line and
  column; a corpus with a false row must fail identically on both sides.
  **The `verify` execution core splits out of `Trulic.Verification`** into the
  new **`Trulic.Verification.Execution`** package (ADR-0023).
  `Trulic.Verification` carries `Microsoft.Z3` and `Microsoft.CodeAnalysis`, so
  every consumer paid for the solver: 111 MB of output, 68 MB of it native
  solver across three RIDs. The execution path calls no solver code.
  `ManifestLoader`, `VerificationExecutor`, `VerificationResult`,
  `ExecutionTrace`, `CapabilityDefaults` and `VerificationPolicy.trulic` move
  down; `Smt/`, `Mutation/`, `Purity/`, `Export/` and `Coverage/` stay above.
  `CanonicalCapabilityDefaults` moves from `Trulic.Compiler` to
  `Trulic.Runtime`; without that move the split still drags Roslyn. Every moved
  type keeps the `Trulic.Verification` namespace, so no consumer edits a
  `using` — the split is a packaging change, not an API break.
  `Trulic.Verification` no longer ships as a package. A CI probe project
  references only the packed `Trulic.Testing`. That gate fails if a
  `Microsoft.Z3`, `libz3` or `Microsoft.CodeAnalysis` file lands in the probe's
  output directory, or if the directory is larger than a stated size budget.
  **The manifest lists the claims it cannot discharge** (ADR-0024). The
  generated manifest gains a `ClaimDescriptors` list. It holds one descriptor
  for each `proof` and `conjecture` block, with its name, position and kind.
  The manifest carries no delegate for them, because a claim needs the solver.
  Without the list, a consumer that reads only the manifest saw a module's
  proofs as absent instead of undischarged. `Trulic.Testing` reports each one
  as a skipped row that names the command which does discharge it.
- **A Roslyn analyzer that refuses a host `System.DateTime` at a generated call
  site** (ADR-0022, #724). `Trulic.Analyzers` is a new surface that ships inside the
  `Trulic.SourceGenerator` package, so a host that references the generator gets
  the rule in its own compilation. `TRULICA001` is an **error**: an implicit
  `System.DateTime` → `System.DateTimeOffset` conversion at a generated call
  site takes the offset from the machine's local time zone, so the same source
  computes a different instant on a different machine.
  This closes the direct call path, which no generated code can observe — C#
  runs the conversion in host code before any generated code executes. The rule
  derives its sites: the receiving symbol is declared in Trulic generator
  output. One rule with no per-construct case therefore covers a `pure` or
  `contextual` function parameter, a `Moment` capability argument, a shape and
  an entity record constructor, a transition entry and its capability
  parameters, a union variant factory and its variant record, a constrained
  alias factory, constructor and validator, and any generated record property
  reached through an object initializer or a `with` expression. The value is
  also followed through the expressions that only choose between values, so a
  conditional or a switch expression in an argument does not hide it.
  A gate drives the shipped corpus — `examples/`, `stdlib/` and the codegen
  snapshot modules — through the generator, reads every public member that takes
  a `DateTimeOffset` back out of the emitted assembly, and fails if the rule
  cannot see one. A new emitter enters the gate as soon as the corpus exercises
  it, with no edit here.
  A host that consumes checked-in `compile emit` output references no analyzer
  and gets no compile-time cover; the boundary parser's acceptance rule is the
  only protection there.
  The new surface has its own CI workflow (`.github/workflows/analyzer.yml`):
  build, unit tests, pack, and a check that the analyzer assembly is really in
  the package's analyzer folder.

- **BREAKING: a `transitions` block's rejection channel must be a declared
  `error`, and neither of the two types its entry methods spell may be
  shadowed** (#628 review). Two band-2 non-overridable errors, both replacing
  a program that passed `compile check` and then emitted C# that does not
  compile.
  **TRULIC2103** refuses a rejection target that resolves to anything other
  than an `error` declaration. An entry method returns
  `Result<Self, E>` and falls back to `E.InvalidState`, and the compiler
  injects that variant only into an `error` — so a `union`, `shape`,
  `entity`, `trait`, `type` alias, or `tag` in that position produced CS0117,
  and a GENERIC union additionally produced CS0305 because nothing supplies
  its type arguments. An `error` cannot declare type parameters, so requiring
  one closes both. An UNRESOLVED target is not reported: the symbol table is
  not guaranteed to see every import, so a claim there could fire on legal
  cross-module code.
  **TRULIC2104** refuses a transition parameter, or a type parameter of the
  declaring shape or entity, that takes the name of the block's state union
  or of its rejection channel **without being declared with that type**. The
  entry method reads members off both (`{Union}.Variants.{X}`,
  `{Error}.{Variant}`, `{Error}.InvalidState`), so a same-named local or type
  parameter captured the name and the lookup landed on the wrong thing
  (CS1061, or CS0704 for a type parameter). A parameter declared WITH the
  captured type stays legal under C#'s "Color Color" rule (§12.8.7.1), which
  keeps `Name.StaticMember` resolving against the type; an alias of that type
  does not, because it emits as its own C# type. A type parameter never
  qualifies, because C# hides the type outright. Neither claimant is
  re-spelled automatically: a parameter name is the emitted host API, and a
  type parameter that takes a type's name has already shadowed that type in
  Trulic, so moving it would change which type the host's fields resolve to.
  The DECLARING type is not covered — it is spelled only in type-argument
  position, where a same-named local does not capture it.
  The rule covers the names the **emitter injects**. A type name the author
  spells inside a guard or a `with` value can hide the same way and is not
  covered; that gap is not transition-specific and is tracked as #717.
  Documented in `docs/language-reference.md` §3.6.1. No corpus module was
  affected: every rejection target in the gated directories already resolves
  to an `error`, and no module names a parameter after either type.

- **BREAKING: projections get a declared error channel — `rejects` with
  short-circuit fold semantics** (#370). A projection is a total
  `(State, Event) -> State` fold by default, and a reject-capable operation
  in a `when` handler — a `reject` statement, or a call to a function that
  declares `rejects` — is now **TRULIC2095**, a band-2 non-overridable error
  naming the offending operation. Previously such a handler had undefined
  behavior: codegen had no error channel and lowered `reject` to a thrown
  exception outside any Result contract. A projection that genuinely derives
  a failure from the stream opts in with `rejects <ErrorUnion>` on its header,
  spelled exactly like a function's clause:
  `projection PaymentLedger handles OrderEvent rejects LedgerError`. With the
  contract the fold's result becomes `Result<State, E>` and `Replay`
  **short-circuits on the first rejection** — the events after it are never
  applied and the read model is not advanced. The emitted reducer surface is
  `Initial`, `Apply(state, event)`, and `Replay(events)` /
  `Replay(state, events)`. The `init` block is the fold's identity element and
  stays total under either regime. Handlers carry the function-shaped
  obligations: rejected variants must belong to the declared union
  (TRULIC3004), a callee rejecting another union is TRULIC2028, each produced
  variant owes a `rejects` verify row (TRULIC3002), and an unused declared
  variant is a dead contract member (TRULIC3003); the happy-path obligation
  (one verify sequence per non-trivial handler, no TCC scaling) is unchanged.
  Projection verify rows may now state `rejects Error.Variant`, but only when
  the contract is declared. A `rejects` verify row credits only the prefix of
  its event list that the short-circuiting fold actually runs — up to and
  including the first event whose handler is reject-capable — so appending a
  provably-dead event cannot discharge another handler's TRULIC3001.
  Documented in `docs/language-reference.md` §3.14. No corpus module was
  affected — no existing projection rejected.
  **Source-level break for consumers of the public AST**: `ProjectionDecl`
  gained a positional record parameter, `TypeRef? Rejects`, in the middle of
  its signature (after `EventUnion`, before `InitBlock`). Positional
  construction and deconstruction of `ProjectionDecl` must be updated.
- **TRULIC2097 — a guarded arm cannot close a `match`** (#587). A guard is an
  arbitrary runtime predicate, so a guarded arm may fail to fire; when nothing
  unguarded covers the domain, every guard being false leaves no arm to run and
  the emitted `switch` falls into its synthesised
  `throw new InvalidOperationException("Non-exhaustive match")` arm — an
  unhandled defect that previously shipped with no Trulic diagnostic at all.
  Only unguarded arms close a match: an unguarded `_`, an unguarded total arm
  per variant of a closed union, or both Boolean literals on a Boolean subject.
  Hard error, band-2 non-overridable. Distinct from TRULIC2077, which names
  *which* variant is uncovered and stays an advisory warning; a guarded variant
  match trips both. Match exhaustiveness is now driven by `CodeRootEnumerator`,
  so refined-alias `check`s and transition-arrow checks / target payloads /
  `with`-updates are analyzed too — positions the previous per-declaration walk
  never reached. A match with no guarded arm is unaffected. No corpus module was
  affected — none relied on a guarded final arm.
- **TRULIC2096 — wrong-arity positional variant application** (#586).
  `Circle(a, b)` against a one-field variant, `Point(x)` against a unit
  variant, and `Shape.Circle()` in value position are refused with a located
  error naming the variant and its declared payload, instead of reaching
  codegen and leaking a raw Roslyn error. Positional form stays legal at 0-1
  payload fields; arity 2 or more remains TRULIC2067's named-record rule.
  Hard error, band-2 non-overridable.
- **Documentation examples can be gated through codegen** (#586). A fenced
  block whose info string carries an `emit` flag must not only pass
  `compile check` but also emit C# that compiles under Roslyn. `compile check`
  stops at semantic analysis, so a documented example could pass it and still
  not build. The §4.7.6 guard examples are the first two blocks to opt in —
  they were previously marked `ignore` and were not checked at all.
- **BREAKING: constrained aliases are nominally isolated at `==`/`!=` and in
  direct-call argument positions** (#374). `==`/`!=` mixing two distinct
  aliases (`userId == orderId`, both aliasing `Integer`) is TRULIC2093; an
  alias compared with its own base type (`email == someString`, `q != 0`) is
  TRULIC2094; a direct function-call argument passing one alias where a
  distinct alias is declared is TRULIC2093. Both are hard errors, band-2
  non-overridable. Only equality is isolated: ordering comparisons against
  the base (`q > 0`) stay legal and evaluate in the base domain, as do
  literal patterns over an alias subject in `match` arms and decision-table
  cells. Alias→base widening stays implicit and legal; within Trulic,
  base→alias enters only at validating landing positions (constructor
  fields, alias-typed argument/field positions, boundary parsers);
  chain-related aliases (`type A: B` vs `B`) widen and are never siblings;
  an operand the binder cannot type stays silent. The explicit unwrap
  spelling is `.Value` (`q.Value != 0`). The coercion lattice is documented
  in `docs/language-reference.md` §3.3.1.

### Removed

- **BREAKING: `Standard.Money` leaves the stdlib** (#388, ADR-0015). The
  stdlib contains only what an adopter cannot author: extern modules
  (`Standard.Security`, `Standard.Encoding`). Money's canonical definition
  moves to the pattern library as `patterns/money.trulic` — a copy-ready,
  self-verifying template owned by the adopter from the moment of copy. The
  `Money.public.txt` ABI pin is retired.

### Fixed

- **A `verify` row's capability label reached the host under the label's own
  casing** (#839). The emitted parameter now comes from the declared capability
  name. The later #1305 change supersedes the temporary acceptance of every
  casing: analysis now requires the exact declared spelling.

- **A zoneless `Instant` literal reached a capability slot** (#839).
  `TRULIC2105` refuses a text that carries no zone at an `Instant` slot, and it
  is what the emitted coercion rests on: a verify row's capability input is
  lowered through the capability's DECLARED type, whose parse assumes UTC for a
  zoneless text rather than refusing it. The refusal reached the named form of a
  function row and nothing else. `RowInputSlots` stopped at the declared
  parameters, so a POSITIONAL capability input — which
  `ManifestEmitter.BuildFunctionCall` target-types from the declaration's
  capability list — was typed by no one; and a transition row's checker filtered
  its slots to declared parameters, which silenced both forms there. So
  `("u", "2026-01-20T12:00:00")` passed `compile check` and emitted
  `DateTimeOffset.Parse(…, AssumeUniversal)`. Under the previous slot type the
  same text was read in the RUNNER'S zone instead (measured: `Pacific/Midway`
  23:00Z, `Pacific/Kiritimati` 22:00Z on the previous day, `Europe/Stockholm`
  11:00Z, `UTC` 12:00Z), so this position could change a verification result
  from one machine to the next. `CapabilityVocabularyAgreementTests` crosses the
  supply form with every surface that declares a capability, and
  `probes/839-a-positional-capability-is-a-typed-slot` classifies the program.
  No module in the corpus supplies a capability positionally, so no shipped
  emitted output moves.

- **Test Explorer groups a Trulic row by module and then by declaration**
  (ADR-0025). A run over 308 rows drew `<Empty Namespace>`, `<Empty Class>`
  and `.` above every row. `VerificationNodes` set no
  `TestMethodIdentifierProperty`. Visual Studio therefore had no namespace and
  no type to group by, so it invented three placeholder levels. Every node
  kind now carries the property: the discovered and executed `verify` rows,
  the undischarged `proof` and `conjecture` rows, and the discovery problems.
  `TargetFunction` is module-qualified, and a declaration name holds no dot,
  so the last dot splits the two. `Fixture.Alpha.Compute` becomes the
  namespace `Fixture.Alpha` and the type `Compute`. A row that names no module
  groups under `Trulic.Testing` — a host-injected entry as `Untargeted`, a
  manifest that would not load as `Discovery`. `MethodName` is the manifest's
  stable row identifier, so the tree's leaf label is unchanged. Navigation is
  unchanged too: the platform serializes the method identifier to
  `location.type` and `location.method`, and the file location to
  `location.file` and `location.line-start`. Neither property overwrites the
  other, and MSTest publishes both on every node it reports.
- **One list type reaches the emitted surface, and `length` is an intrinsic in
  both owners** (#728). `filter`, `map` and `sort` materialized their LINQ
  result as `ImmutableList`, while every other list-valued position emitted
  `TrulicList`. C# generic inference does not consider a user-defined
  conversion, so `TrulicString.Length` lost its `TrulicList` overload and bound
  to the `string` one — CS1503 naming `string` for a list receiver, on a
  program `compile check` had accepted. `.get` and `.set` failed on the same
  receiver with CS1061, because the runtime's instance members do not exist on
  `ImmutableList` at all. The intrinsics now materialize through
  `TrulicList.From`, which closes all three at the source: an intrinsic applied
  to an intrinsic result binds like an intrinsic applied to a parameter.
  `CollectionIntrinsicReceiverGridTests` crosses six receiver shapes against
  twelve members and both binding forms, with clean as the default, so a new
  intrinsic cannot reintroduce the split.
- **`x.length()` is accepted, and the §3.12 table is complete** (#728).
  `length` was lowered by the emitter and absent from `IntrinsicMemberCalls`,
  so the two owners of the intrinsic vocabulary disagreed: the emitter carried
  a branch for the call spelling, and the unknown-member-call analyzer refused
  it first with TRULIC2002. `length` now sits in the reserved set with its
  three receivers — `String`, `List` and `Map` — and the generated table in
  `docs/language-reference.md` §3.12 states twenty members instead of
  nineteen, which is what its own prose already claimed.
  `IntrinsicVocabularyConvergenceTests` reads the two sets from their separate
  subjects and fails on any future disagreement.
- **The parenthesis grid states its properties instead of storing 11,177 lines
  of golden.** The golden pinned every character of 2,585 cells, and a failure
  printed near 400 KB with no usable diff. A diff nobody reads gets
  regenerated, not reviewed. Three derived properties replace it, and each one
  answers a question the others cannot. The render re-parses to the same tree,
  so a needed parenthesis cannot be DROPPED. Every parenthesis pair the render
  holds is REQUIRED, tested by removing it and re-parsing — the only side that
  sees a parenthesis the printer ADDS, because that one leaves the tree alone.
  The render writes no two spaces in a row, which is the token spacing a tree
  comparison cannot see. Every mutation the golden killed still dies, and the
  counts are in the pull request. The property found what the golden hid: the
  printer writes 92 parenthesis pairs the grammar does not need. Removing one
  changes what a user sees, so `FormatterPrecedenceGridTests` records them and
  does not fix them. It records each one by IDENTITY — the cell it lives in, in
  the grid's own shape-and-position coordinates. A total cannot see a swap: one
  branch stops writing a known pair, another starts writing one elsewhere, the
  total holds at 92, and no tree moves. A pair that arrives, disappears or moves
  now fails, and the failure prints the difference and not the set.

- **`compile format` keeps every term of a colon-bound expectation, and keeps
  a nested one nested.** The formatter deleted a term:
  `Total: > 30.00 && x + y` printed `Total: > 30.00 && + y`. Two parser
  productions give a comparison a left operand the author never wrote, and a
  printer that writes either form back must put that operand back. One printer
  asked `ComparisonPatterns` and the other did not, so it factored a field out
  of every chain entry — including entries that never held it.
  Three defects, one cause:
  - a chain entry the bound field does not root lost its left operand.
    `&& x + y` printed `&& + y`, and `&& Total + y` did the same: the printer
    read the operator and the right operand, and never asked whose comparison
    it was.
  - a chain entry that nests logical operators lost its parentheses.
    `Total: > 1 && (a || b) && c` re-parsed as a different tree, because the
    printer walked into a right operand the author had already grouped.
  - a nested structural expectation was flattened. `Line: { Qty: > 0 }` printed
    `Line.Qty > 0`, which is the colon-less form TRULIC2068 refuses — so
    `compile format` turned a file that passed `compile check` into one that
    fails it. The parser records no path for a nested block, so the inverse
    reads the block's path back out of the paths its entries share. An entry
    may carry a sub-path of its own (`Line: { Detail.Qty: 2, Price: 3 }`), so
    the block's path is the longest prefix EVERY entry shares; the first
    entry's path alone would leave each sibling outside the block.
  `ComparisonPatterns` now owns all three inverses and hands a printer the
  decomposition rather than the tree, so a printer cannot reach the leading
  form without the operand that belongs to it.
  `FormatterComparisonInverseGridTests` derives its axes from the parser — the
  positions from the IL of the productions that synthesize a left operand, the
  operators and the chain connectors by probing each position — and asserts
  every cell re-parses to the same tree. A nested block crosses the SHAPE of
  each entry's path with the COUNT of entries, because reading the block's path
  back depends on both. Idempotence cannot state that property: both of its
  sides come from the printer, so a dropped term is dropped identically twice
  and the check passes.
  The grid's two halves answer two questions, and each is blind to the other's.
  The tree comparison ignores layout by construction, so every cell also holds
  DERIVED layout rules over the text: no line past the width where the TEXT
  shows a break, indent depth EQUAL to the nesting the delimiters carry, no
  trailing whitespace, exactly one trailing newline, blank lines as separators
  only, the trailing comma a break adds, and idempotence at one width. Each cell
  is rendered wide and narrow, because the nested block prints on one line at
  the default width. No rule asks the printer: a rule that reads a second render
  takes both of its sides from the subject, and then a lost break point is
  invisible to it.
  Reading the block's path back is bounded by the SHORTEST entry, not the
  first, so the entry shapes cross a two-segment sub-path and a bare entry whose
  path is a strict PREFIX of another's — the arrangement that puts a short entry
  after a long one. The tail axis crosses where a chain tail is ROOTED as well:
  under the block, at the block's own path, away from it, or away and deeper
  than it. Those dimensions are what tell the block's real bound from narrower
  ones that agree on every simpler shape.

- **`compile format` keeps every parenthesis the grammar needs** (#440). The
  formatter rewrote legal files into illegal ones, or into different programs.
  Seven positions lost their parentheses:
  - a rounded division as the left operand of `*` or `/`. The printer gave
    `a / b rounded HalfUp to 2` the precedence of those two operators.
    `rounded` is a suffix one level above them, so
    `(a / b rounded HalfUp to 2) * 2` lost its parentheses and the parser
    rejected the result.
  - the base of a `with`. `ParseExpr` accepts one `with` suffix, so `with` does
    not nest. `(box with { Width: 1 }) with { Height: 2 }` lost its parentheses,
    and the text no longer parsed.
  - the operand of a unary. The parser reads that operand with
    `ParsePostfixExpr`, so unary does not nest either. `-(-a)` printed `--a`.
  - the target of a call. The printer took no decision there at all, so
    `(a + b)(1)` printed `a + b(1)`.
  - the object of a member access over a type-name path. `ParseAtom` reads a
    type name and every dotted segment after it as one qualified name.
    `(S.X).A` printed `S.X.A`, which is a qualified name and a different Logic
    Hash.
  - the operand of a comparison pattern in a `match` arm or a `table` row.
    `ParseComparisonPattern` reads that operand with `ParsePrimaryAtom`, which
    is tighter than every other position. `<= (-100.00)` printed `<= -100.00`,
    which no parse reads back. `>= (100.00 + bonus)` printed
    `>= 100.00 + bonus`, which is a different program and passes `compile
    check` both before and after.
  - the operand of a colon-bound comparison in a `verify` expectation.
    `Flag: > (a && b)` printed `> a && b`, which the chain reads as
    `(Flag > a) && b`.

  No corpus file was affected at any line width.

- **Declared types propagate through calls, comparisons and `let` bindings, so
  a non-total `match` over one is diagnosed instead of throwing at run time**
  (#603). `ExpressionTypes.ResolveDeclaredType` — the binder's single owner of
  "what type does this expression denote here" — handled identifiers, member
  paths, literals and `+ - *`. It now also reads a **call**'s declared return
  type (local or imported, under every qualifier spelling the import admits),
  types a **comparison / connective / `!`** as `Boolean`, and inherits a
  **`let`** binding's type from the scope `BoundSites` threads. TRULIC2097
  consequently reaches the three subjects #603 listed — `match StatusOf(n)`,
  `match (x > 0)`, `let t = s; match t` — each of which previously passed
  `compile check` and threw `InvalidOperationException("Non-exhaustive
  match")`. It is DECLARED-type propagation, never inference from context: an
  unresolvable callee, a name two visible modules claim with different return
  types, a generic return type (`Option<T>`, `Result<T, E>`), a
  `rejects`-bearing or `extern` callee (a handling `match` over its call sees
  the `Result`, not the declared success type), a directly or transitively
  emitting callee (its call carries a `DomainOutcome`), an imported callee
  whose return type *name* this module rebinds to a different declaration
  (a shadowed built-in, or two same-named unions), a computed value whose type
  is *synthesised* as a built-in name (a comparison, a connective, `!`,
  arithmetic, a literal) inside a module that rebinds that name — `union
  Boolean { Yes No }` is legal, and the synthesised name carries no declaration
  to pin it — a division, a
  lambda parameter and an untypeable `let` initializer all stay untyped and the
  rule declines — over-firing a non-overridable error is the worse failure.
  Composes with the variant-value widening on the shared syntactic shape:
  `Union.Variant(…)` and `Qualifier.Function(…)` are the same CallExpr
  spelling, so exactly one index may claim it — a spelling both a visible
  union's variant and an imported function answer to declines, and a qualified
  head bound as a value in scope keeps its member-path meaning. The
  twin fixtures (`Sm` vs `Bg`, identical but for one type name) are pinned in
  both directions as the regression guard against reintroducing inference.
  Three adjacent analyzers inherit the same evidence and now judge what they
  previously declined: TRULIC2093 (distinct-alias mixing) over a call result,
  TRULIC2098 (foreign-union variant pattern) over a call subject, and the
  verification tier's decision-table columns bound by a `let` over a comparison
  — which move from `Refused` to a real proof, with the holed twin reporting
  `Failed` and its witness. Base-vs-head `compile emit` and `compile verify`
  over `examples`, `stdlib`, `patterns` and the four dogfooded toolchain
  modules are byte-identical: the corpus contains none of the newly-typed
  shapes, so the movement is demonstrated by dedicated differential fixtures
  rather than by the sweep.
- **A `match` on an error-typed subject now emits compilable C# in both
  spellings, and variant resolution has a single owner** (#613).
  `UfcsRewriter` built its pattern-qualification index from `UnionDecl` only,
  so error declarations were invisible to it: bare arms (`Nope =>`) stayed raw
  identifiers (CS0103) and qualified arms (`Rej.Nope =>`) rendered the static
  factory value where a type pattern is required — no spelling of the match
  emitted, for declared variants and the injected `InvalidState` alike. This
  was the third consecutive review round to find a consumer answering "what
  variants does this union have" from raw declarations or a union-only index,
  so the fix is structural: a new module-level variant-domain owner
  (`VariantDomains`) answers "does this variant name exist / who owns it /
  what is its payload" with the EFFECTIVE variant set (extern-injected
  `Unexpected`, transition-rejection-injected `InvalidState`), keyed both by
  symbol and by name. Every name-resolution consumer now routes through it —
  `UfcsRewriter`, `UndefinedReferenceAnalyzer`, `VariantConstructionAnalyzer`,
  `ModuleAnalysis`'s payload indices, `TaintAnalyzer`'s payload lookup,
  `TransitionAnalyzer` (which the owner's symbol-keyed lookup absorbs from
  `SubjectUnionOf`), `ExpressionEmitter`'s factory registry,
  `ManifestEmitter`'s variant resolution, and `CrossModuleGraph` — while
  author-facing validation and rendering deliberately stay on the raw AST.
  The owner also closes a pre-existing gap the routing surfaced: the
  `ExternFault` built-in has no AST declaration, so the payload index never
  carried `Unexpected`'s fields and a table over an
  `Unexpected { Detail: d }` arm binding was waved through by its catch-all
  or refused as unresolvable; the built-in domain now contributes, so such
  tables are checked (including row reachability).
  `VariantOwnershipRatchetTests`' shrinking allow-lists record the migration;
  the probe corpus and construct matrix pin the fix.

- **A bare variant pattern in a projection handler now lowers to a qualified
  type pattern** (#595). `UfcsRewriter` qualifies a bare `match` pattern from
  the subject's resolved type, but a `when` handler's scope typed neither
  subject spelling: the implicit `state` accumulator was not in scope at all,
  and the event-payload binding was typed by its bare variant name — a name
  with no declared fields, so `evt.<field>` never resolved. Patterns over
  either therefore emitted unqualified and the generated reducer failed
  `CS0103` while `compile check` stayed silent. The handler now binds the same
  scope `Binding.CodeRootEnumerator` and `TransitionAnalyzer.ProjectionScope`
  already model — `state` typed by the projection's state shape, the binding
  typed owner-qualified as `Union.Variants.Variant` with the variant's payload
  fields overlaid — which covers every pattern position a handler holds: match
  expressions and statements, guarded and unguarded arms, nested matches,
  `let`-bound subjects and `table` rows. Two neighbouring scopes carried the
  same gap and are fixed with it: a refined alias's `check` now binds `value`
  to the alias's base (over a union base a bare arm pattern emitted
  unqualified), and match **arm bodies** are now walked at all — the parser
  wraps every arm body as a block or a statement node, so their contents had
  never been rewritten, leaving a nested match's patterns bare, a UFCS call
  un-lowered, and a bare shape-field reference inside a transition without its
  `self.` prefix. `QualifyVariantPattern` also accepted only the two-part
  `Union.Variant` spelling, so an alias- or module-qualified pattern
  (`L.Ev.Stopped`, `Alpha.Lib.Ev.Stopped`) fell through and the prefix — a
  Trulic-level name with no C# counterpart — was spliced verbatim into the
  emitted type pattern (CS0103); only the segment immediately before the
  variant is now read as its owner, the rule the named-record branch already
  used, and the prefix left of it must name a module this one can see — its own
  name, an imported module path, or an import alias — so a pattern qualified by
  a module that was never imported is left exactly as written instead of being
  re-rooted onto the subject's union. Nothing at the Trulic tier reports that
  spelling (TRULIC2098 judges a pattern against the unions of the import
  closure, and an unimported module contributes none), so leaving it verbatim
  keeps the emitted C# as the thing that refuses it — the behaviour on `main`.
  Re-rooting it would have replaced that refusal with a clean compile of the
  wrong branch. A `match` arm's own bindings now shadow the host shape's fields
  across the arm's guard and body, as a lambda parameter already did: inside a
  transition an unqualified field reference is rewritten to `self.<field>`
  before scope is consulted, so `Wrapped(V) => V > 100` over a shape that also
  has a field `V` read the shape instead of the
  payload. Both spellings compile, so only executing the verify tells them
  apart. That shadowing is applied at **every nesting depth**: sub-patterns
  nest (`Wrap(Box(V))`), so the binder that collides with a field is not always
  the outermost one, and a one-level walk let a nested binder be silently
  rewritten to `self.<field>`.

  The payload lookup that types the handler binding reads the variant-domain
  owner (#613) rather than a second index built here, so `UfcsRewriter` asks
  one question of one owner for both variant names and payloads.

- **A lowered UFCS call now names the class it is emitted from.** UFCS lowering
  turns a member access into a **bare** call (`value.Validate()` →
  `Validate(value)`), and a bare name resolves only inside the module's own
  `…Functions` class. Wherever a lowering happened outside that class the
  emitted C# named nothing: a shape or entity `check` (`check V.Positive()`), a
  refined alias's `check`, a transition arrow's `check`, a projection handler's
  body. The call is now qualified with its owning functions class at exactly
  those emit targets; a function's own body and checks emit *into* that class,
  where a bare call already binds to its sibling, and are left unchanged.
  Two consequences worth naming:

  - The refined-alias case failed **silently**. An alias emits its own
    `public static bool Validate(TBase value)`, so an unqualified lowered call
    to a user function named `Validate` bound to that method instead — passing
    `compile check`, compiling clean under Roslyn, and recursing until the
    stack overflowed at run time. The emitted text and the executed outcome are
    both pinned now (`ufcs-emit-target`).
  - A transition's lowered receiver is rooted on `self`. `check V.BigEnough()`
    lowered to `BigEnough(V)`, dropping the `self.<field>` rewrite the receiver
    needed, so the receiver was as unresolvable as the callee. The receiver is
    typed from the raw identifier and emitted through the expression walk.

  A rendered `<remarks>` constraint keeps the **source** spelling
  (`value.Validate()`), not the lowered call: the rewrite exists for the
  emitted code, and the Markdown and JSON doc artifacts — rendered from the
  un-rewritten AST — already read that way.

  Every emitted file for `examples`, `stdlib`, `patterns` and the dogfooded
  toolchain modules is byte-identical against the current `main`, and no
  verification outcome moved. That sweep says nothing about whether this change
  is safe: it holds only code written before it, and no corpus module lowers a
  UFCS call outside its functions class, nests a pattern binding, or calls a
  function on a projection's `state` or a refined alias's `value`. Every defect
  above was found by a hand-written probe and is pinned by a targeted test, not
  by the sweep. Three further consequences fall outside the corpus and are
  equally invisible to it:

  - The **TRULIC2095** obligation (a reject-capable operation in a total
    projection handler) now fires on programs previously accepted, because the
    handler's event payload finally types and a UFCS call through it lowers
    into a call the analyzer can see. It is a band-2 non-overridable error, so
    an affected projection must declare `rejects` or stop calling the rejecting
    function. It fires **asymmetrically**: only when the event union is
    declared in the same module, since the analysis path's union index is not
    populated with imports (#622).
  - **Logic hash values move** for any program whose lowering changed — a match
    arm body that now rewrites, a newly-qualified pattern, a newly-typed
    subject. Cached proofs for those targets are invalidated and re-discharge
    on the next run. No corpus target moved.
  - The functions-class qualifier is scoped to **C# source emission**, so the
    SMT VC encoding, the proof and conjecture claim keys, and the logic hash
    never see it: a program whose only change is this qualification keeps its
    cached proofs.

- **An alias-qualified reference no longer leaks the alias into the emitted
  C#** (#593). `reject L.OrderError.NotFound` — a variant of an imported error
  union reached through the import's `as` alias — lowered the alias verbatim.
  An import alias names a *Trulic* module and has no C# counterpart, so the
  program passed `compile check` and then failed to build with `CS0103: The
  name 'L' does not exist in the current context`. This was never
  `reject`-specific: it covered every expression position — function bodies and
  preconditions, transition arrows, projection handlers, plain union values —
  plus the `is <Variant>` test a verify block's `rejects` expectation lowers to
  and the `emits [...]` event test, both in the verification manifest. The
  qualifier is now resolved away at emission, so every spelling lowers to
  exactly what the unqualified one does. The two module-qualified spellings
  (the module path's last segment and the full path) leaked the same text but
  were **not** broken: `EmitNamespaceResolver` applies any `namespace_prefix`
  uniformly, so C# enclosing-namespace lookup resolved them either way — they
  are normalised for consistency, not repair. A qualifier on a `match`/`table`
  *pattern* is a separate defect in pattern qualification and is not addressed
  here (see #595, #613). No corpus emission changed: the whole emitted corpus
  is byte-identical, and no `compile verify` outcome moved — but that guarantee
  is only as wide as the in-tree corpus, which contains no module that binds a
  name colliding with one of its own import qualifiers, none at all that does
  so inside a `verify` block, and not one `example` block anywhere in it whose
  value contains a `match`. The sweep is structurally blind to every path this
  change enables. It is evidence of no REGRESSION on existing code and nothing
  more; the targeted tests and probes below are the only evidence about the new
  behaviour.
  <br>**Known limitation.** A dotted name is a member path exactly when its
  head is a value, and the emitter cannot tell the two apart from the segments
  alone — `Contact.Email.length` over a field named `Contact` reads identically
  to the same text under `import Probe.Contact`. The strip therefore asks the
  binder and **declines whenever the head is a name the module binds anywhere**
  (a field, parameter, transition-entry parameter, lambda or pattern binder,
  and every such binder inside a `verify` / `proof` / `conjecture` block).
  In a module that both imports `X` and binds a value named `X`, an
  `X`-qualified reference is left un-lowered and still fails to build — loudly,
  exactly as before, never silently re-bound to a different member.
  <br>The guard reads its roots from a new `Binding/ExpressionRootEnumerator`
  — the code roots `CodeRootEnumerator` reports PLUS everything else an emitter
  lowers: the specification-block rows, **`example` assignment values on shapes
  and entities**, and **`@Tag(…)` argument values**. `CodeRootEnumerator`
  answers "what does verification generate obligations for" and stops at
  executable code, but `ManifestEmitter` lowers every `verify` row,
  `ShapeEmitter`/`EntityEmitter` every `example` value, and `CommonEmitter`
  every tag argument through the same `ExpressionEmitter` that performs the
  strip. Sourcing the guard from the VC roots alone made a `match` binder in
  those positions invisible: the qualifier was registered, the arm's member
  path was rewritten, and a false claim reported `Verified` — or a shipped
  `example` flipped from `false` to a tautological `true` — with no Trulic and
  no C# diagnostic. `BoundNames` now owns no traversal at all — it reads
  binders from `BoundSites`, the single owner — and `AstWalk.Children` /
  `BoundSites.Visit` now descend into a rounded division's `by <increment>`,
  the one remaining edge an emitter lowered and no binder walk reached.
  <br>What keeps that list complete is no longer review. `BindingWalkConvergence
  Tests.EveryAstEdgeAnEmitterLowers_IsReachableFromTheBinderRoots` **derives**
  the lowered positions from the emitters themselves — call graph backwards
  from `ExpressionEmitter`'s lowering entry points, forwards through the
  AST-returning helpers those methods delegate to, keeping the property getters
  that can host an expression — and differences them against what the binder's
  traversals live-read (reachability on both sides, so a helper the enumerator
  stopped calling stops counting). A position an emitter starts lowering fails
  the gate until it is enumerated, or entered in an explicit residual list whose
  five entries are the whole of the derivation's edge-level imprecision — each
  a structural read of a union variant / trait / tag declaration's fields, and
  each resting on a premise a companion test asserts (a tag argument reaches an
  emitter only through shape/entity field and function/transition/facade
  parameter emission). The earlier gate asked whether a node held a
  specification block, so it could only ever see the round in front of it.
  <br>The registry's census of what an import exports moved to
  `EmittedTypeNames.DeclaredIn`, joining the rest of the "what lands in C# under
  a writable name" rules, and gained the projection it was missing: a
  projection's state record carries the projection's own name, so a
  qualifier-reached projection now strips like any other declaration.
- **The SMT match-exhaustiveness obligation is no longer skipped for a
  bare-variant arm** (#601). `MatchExhaustivenessGenerator` carried its own
  answer to "what closes a `match`" and accepted **any** unguarded identifier
  pattern as a catch-all. A bare identifier is how a union variant is written,
  so `match s { Draft => 1 … }` read as closed and the under-guards
  verification condition was suppressed silently — a soundness-direction hole,
  not a spurious failure. The generator now asks
  `MatchArmSubsumption.ClosedByUnguardedArms`, the single owner shared with the
  emitter's dead-arm drop, TRULIC2086 and TRULIC2097. The discharge carried the
  same wrong premise one level down — it bound an arm-local identifier to the
  subject, a binding pattern the language does not have — and now encodes the
  wildcard `_` only, binding the subject by its own name so a guard reads it.
  Subject typing moves onto the binder (`CodeRootEnumerator` + `BoundSites`),
  so a lambda parameter shadowing an outer name is no longer typed by the outer
  one. A site whose subject may be narrowed by context this tier does not model
  is `Refused` rather than answered: an enclosing path guard, a function
  precondition, a `let`-bound subject, or — since the binder records narrowing
  lexically and an early-exit guard clause leaves none recorded — any other
  reference to the subject in the same code root. No corpus obligation changed
  state.

- **BREAKING: the closed rejection set is closed over the union, not the
  variant name** (#370, TRULIC3004). Two error declarations may each declare a
  variant of the same name, and the closed-set check compared bare names — so
  a function or projection declaring `rejects E1` silently accepted
  `reject E2.Boom`, passed `compile check` with zero diagnostics, and emitted
  `Result.Error<…, E1>(E2.Boom)`, which the C# compiler rejects with CS1503.
  The comparison is now on the resolved owning declaration; when the written
  union differs the diagnostic names the variant and both unions and points at
  the offending `reject` / `check … rejects` rather than the declaration
  header. Plain variant membership is reported exactly as before when the
  written union is absent or unresolvable. Programs that relied on the hole
  were never compilable, but they now fail at `compile check` instead of at
  build time.
- **Union payload destructuring emits compilable C#** (#586). A `match` or
  `table` pattern that destructures a variant's payload positionally
  (`Circle(r)`) was emitted verbatim as a C# positional pattern over the
  generated `Union.Variants.X` record, which has no `Deconstruct` — so the
  generated code failed with CS0246 on the variant name and CS0103 on every
  binding. Every position was affected: match-expression arms, match-statement
  arms, guarded and unguarded, `table` rows, and the pattern predicates in a
  verification manifest. The language reference's own guard example
  (§4.7.6) was one of them. Positional patterns now lower to a property
  pattern over the variant's declared payload fields, the same lowering the
  named-record form (ADR-0013) already used; the emitted host ABI is
  unchanged (no `Deconstruct` is added).
- **Named-record arm bindings are visible to the guard and body** (#586).
  `Rect { Width: w, Height: h } when h > w` raised a false TRULIC2002 on both
  bindings — the reference analyzer re-derived arm bindings and handled only
  the positional form. It now reads them from the binder
  (`ExpressionTypes.ArmBoundNames`), which has always covered both spellings.
- **Match guards no longer make TRULIC3005 unsatisfiable** (#403). A `when`
  guard adds to a function's TCC (`+1` for the guard, `+1` per `&&`/`||`
  inside it) but the runtime trace fingerprint recorded only the arm index, so
  a two-arm guarded match could produce at most 2 distinct traces while its
  TCC-derived obligation demanded 3 or more — an obligation no set of verify
  rows could satisfy. Guard outcomes are now part of the fingerprint: each
  operand of a guard's short-circuit chain records whether it decided the
  guard, so a guarded match contributes traces per (arm index × guard outcome
  path) and the obligation stays reachable. Complexity counting is unchanged,
  guard-free bodies fingerprint exactly as before, and short-circuit
  evaluation is untouched. Source coverage now reports guard outcomes, gated
  on the chain enclosing the match rather than on the arm the guard may veto.
  A statement-position guarded wildcard arm also emitted uncompilable C#
  (`case _ when …`, CS0103); it now lowers to `case var _ when …`.

### Changed

- **BREAKING: `ValidationError` is reshaped to the `ParseError` contract**
  (#475). The record is now `(Path, Code, Message?)` — field order matches
  `ParseError`, `Message` is optional and nullable, and `Path`/`Code` are
  null-guarded at construction. `ToString()` renders as `ParseError` does
  (`Code at "Path"` / `Code at "Path": Message`), so the two boundary error
  kinds construct and read identically.

- **BREAKING: `Result` and `TrulicList` complete the no-null policy** (#475).
  Wrapped values are never null, rejected at the write boundary as `Option`
  (#511) and `TrulicMap` (#517) already do: `Result.Ok(null)` /
  `Result.Error(null)` throw `ArgumentNullException`; `Result.Map`/`MapError`
  selectors returning null throw `InvalidOperationException` naming the
  selector; `TrulicList.Add`/`SetItem`/`Repeat`/`Of` reject null elements
  (`Of` names the offending index), the `ImmutableList<T>` conversion rejects
  null lists and null elements, and `UpdateItem`'s delegate must return a
  non-null value. `ValidationResult.Ok(null)` now throws transitively through
  the `Result.Ok` guard. `default(Result<,>)` is unaffected — it still hashes
  and propagates through `Map`/`Bind` without throwing.

- **BREAKING: `TrulicMap.Of` rejects duplicate keys** (#475). Instead of
  silently keeping the last value, `Of` throws `ArgumentException` naming the
  colliding key and entry index. `Set` stays last-wins by design (the explicit
  overwrite operation), and the generated boundary parsers keep the
  conventional last-wins contract for duplicate JSON keys.

- **BREAKING: `Standard.Security` numeric vocabulary is `Integer`** (#475).
  `Crc32` returns `Integer` — the canonical unsigned CRC-32 value (check
  value 3421780262, 0xCBF43926) instead of a signed `Int32` reinterpretation —
  and the module's remaining `Int32` uses (`SecurityError.WeakSalt` /
  `WeakIterations` fields, the `iterations` parameters) align with
  `Standard.Encoding`'s `Integer`, changing the stdlib ABI pin.

- **BREAKING: `DivisionError` is no longer a built-in error** (#355, ADR-0009).
  Division by zero is a *defect* — it throws at runtime, is never a domain
  outcome, and carries no error-union representation — so the previously
  auto-synthesized `DivisionError` is removed from the built-in surface. An
  unguarded divisor is still the compile error `TRULIC2053`, and a divisor guard
  now rejects the author's own domain error (`check d != 0 rejects MyError`)
  rather than a built-in. `rejects DivisionError` referencing the old built-in
  now resolves like any other undeclared type (`TRULIC2001`); a user may still
  declare an error named `DivisionError`. The language reference's §4.8 division
  section is rewritten into one coherent story (real Decimal division, defect
  divisor guards, explicit integer narrowing).

- **Upgraded Spectre.Console to 0.55.x** (`Spectre.Console` 0.55.2,
  `Spectre.Console.Cli` 0.55.0 — the CLI package now versions separately). The
  command contract gains a `CancellationToken`, now observed across the
  long-running commands: `compile verify` forwards it into the verification
  runtime, `check` / `docs` / `proof status` honor it in their per-file loops,
  and `lsp` threads it into the language-server bootstrap — so Ctrl-C cancels a
  run.

### Added

- **BREAKING: `TRULIC2092` — `with` writes to transitions-governed fields are
  a hard error** (#365). A `with` update that assigns a field named in a
  `transitions on` block outside that block bypassed the transition graph,
  making `forbidden` edges trivially re-enterable. The analyzer now rejects
  every such write it can attribute to a governed declaration: direct
  (`o with { Status: … }`), deep-path (`o with { Items[0].Status: … }`),
  and through resolvable bases — call results, `let` bindings, match-arm
  payload bindings (declared unions and `Option`/`Result`), `.Value`
  unwraps, indexed bases, and `map`/`filter` lambda parameters. Transition
  arrows remain the only sanctioned mutation path; construction
  (`Order { Status: … }`) stays legal because it creates initial state
  rather than traversing an edge. Non-overridable via `trulic.json`.
  Existing code that flipped a governed field with `with` must declare the
  change as a transition.

- **Pinned `VerificationResult` schema** (#293). The four-state
  (`Verified` / `Failed` / `Unverified` / `Refused`) verification-result shape
  produced by `Trulic.Verification` is now frozen at
  `docs/spec/verification-result.schema.json` (schemaVersion 0.1) with a
  companion `verification-result.CHANGELOG.md`, following the `doc-artifact` /
  `parse-result` discipline. The schema mirrors the C# record verbatim;
  `VerificationResultSchemaTests` is the CI drift gate (reflection bijection
  over fields + enums, plus serialized-instance conformance) that fails if the
  record and schema diverge. External consumers can parse `compile verify`
  output against a versioned contract. The #207 `@from-proof` provenance triple
  is explicitly deferred until proof-apply stabilizes.

- **Pattern library: `patterns/money.trulic`** (#434, #395). The reconciled
  Money template: signed amounts (the dead `NegativeAmount` contract is
  deleted), currency-guarded comparisons rejecting `CurrencyMismatch`, and
  `Allocate`/`AllocateEvenly` — largest-remainder allocation at the
  minor-unit scale with a verified conservation witness (parts always sum to
  the whole). Scalar `Divide` is deliberately absent. Decision points
  (signedness, remainder rule, minor unit) are marked in the file.

- **Check clauses on extern functions** (#436). An extern may declare
  `check ... rejects ...` preconditions; the generated wrapper runs the
  guards before the host implementation. Requires the `Result<T, E>` return
  form — a checked bare-return extern is rejected with `TRULIC2064`.
  `Standard.Security` uses this to enforce PBKDF2 parameter floors:
  salt >= 8 bytes (`SecurityError.WeakSalt`) and iterations >= 100 000
  (`SecurityError.WeakIterations`), with known-answer vectors recomputed at
  the floor boundary. `VerifyPbkdf2Bytes` stays floor-free so
  legacy-parameter hashes remain verifiable.

- **`List.Repeat(item, count)` intrinsic** (#395). Count-driven list
  construction (empty for a non-positive count); `List.Repeat(_, 0)` is the
  typed empty seed for a `.fold`.

### Fixed

- **`Integer / Integer` no longer emits uncompilable C#** (#531). A `Decimal`
  division result flowing into an integer position — an `Integer`/`Int64`/`Int32`
  return, an integer-annotated `let`, or an integer-typed construction field —
  used to lower to `decimal` assigned to a `long` (a Roslyn error escaping to the
  user). Trulic's `/` always yields `Decimal` and never silently truncates, so
  the narrowing is now refused in analysis (`TRULIC2076`) pointing at the
  explicit conversion `… rounded Floor to 0`. A new `NumericNarrowingAnalyzer`
  stands up the minimal numeric-type inference the rule needs (arithmetic
  classification with `/` fixed to `Decimal`, alias chains like
  `type Quantity: Integer` resolved). The `/` emit form (decimal division) and
  mixed `Integer`/`Decimal` and `Decimal`/`Decimal` division are unchanged.

- **Check-clause rejections count as used in contract validation.** A
  variant produced only by a `check ... rejects` guard is no longer a false
  dead-contract-member warning (TRULIC3003), and it now correctly owes a
  rejection verify row (TRULIC3002) — aligning the validator with the
  rejection-completeness VC family.

- **SourceGenerator/CLI codegen parity** (#234). The build-time source
  generator and the `compile verify` CLI path now share one emit orchestration
  (`CodeGenPipeline.EmitProject`), guaranteeing byte-identical generated C# for
  the same input and consumer configuration. `CodegenPathParityTests` pins the
  invariant — driving the real generator through a `CSharpGeneratorDriver` and
  the CLI emit path over the snapshot, examples, stdlib, and `samples/bad`
  corpora — and asserts identical sources and diagnostics. See
  `docs/architecture.md` §2.

- **`if`-reject → `check` precondition analyzer** (#209). A top-of-function
  `if (cond) { reject E; }` guard is flagged with an advisory `note`
  (`TRULIC6001`/`TRULIC6002`) suggesting the declarative `check !cond rejects E`
  precondition — which, unlike the imperative guard, surfaces in docs, feeds
  structured error-data inference, and lowers to proof `requires`. Compound
  conditions (`TRULIC6003`) and reject chains (`TRULIC6004`) are flagged but not
  auto-applied. Apply the rewrite from the editor with the **Convert to
  precondition check** quick-fix, or across a tree with the new `compile fix`
  command. Every `TRULIC6xxx` code is overridable via `trulic.json`. Allocates
  the `6xxx` diagnostic range for refactoring suggestions.

- **Source generator crashed on same-named types across modules** (#234). Two
  modules legitimately declaring a type with the same simple name in different
  namespaces (e.g. `Examples.Core.OrderStatus` and
  `Examples.EventsAndProjections.OrderStatus`) made the generator throw
  `ArgumentException: hintName must be unique` — while the CLI path compiled
  fine. Colliding domain-type hint names are now qualified with the full
  (dotted) module name (`Examples.Core.OrderStatus.g.cs`); unique names keep
  their bare hint (`Order.g.cs`), so the two paths agree and multi-module
  projects build. The qualifier and the manifest hint use the verbatim module
  name (not a `.`→`_` sanitisation, which would collapse `Acme.One` and
  `Acme_One`), so the result is collision-proof. Emission is also
  order-independent: modules are emitted in canonical order and that same
  order is what the emitters see, so cross-module hint qualification is
  deterministic and the generator and CLI agree regardless of file-discovery
  order.

- **Build-time diagnostics now carry their real codes and positions** (#234).
  The source generator previously collapsed every diagnostic to a fixed
  `TRULIC0002`/`TRULIC0003` rule at no source location; it now reports each
  under its actual `TRULICxxxx` code with line/column, matching what
  `compile verify` surfaces (so an editorconfig rule can target a specific
  Trulic diagnostic). Parse diagnostics also carry their originating `.trulic`
  file, so IDE/MSBuild consumers can navigate to the right file in a
  multi-file project.

- **Readable CLI output in non-TTY contexts** (#325). When stdout is a pipe,
  redirect, or CI log, output no longer collapses to Spectre's overflow
  ellipsis: Spectre 0.55 strips color/ANSI on redirect on its own, and the CLI
  pins a wide profile width — the one thing Spectre still can't recover without
  a terminal (spectreconsole/spectre.console#1782) — so tables, summaries, and
  help render in full. Interactive TTY rendering is unchanged. Diagnostic
  snippets also now honor `NO_COLOR` by presence per the
  [standard](https://no-color.org/), matching an empty value.

### Removed

- **`trulic init` command** (#342). The scaffolder produced only a three-line
  `.trulic` stub and a `.gitignore` entry — no `.csproj`, generator reference,
  or pinned tool manifest — and its "next steps" still pointed at the removed
  `compile run`. Removed pending a from-scratch rebuild that emits a buildable,
  toolchain-wired project (#342).

## [0.2.0] - 2026-06-02

Verification-depth release: the unified in-process verification runtime,
property-based proof / conjecture, decimal SMT encoding, whole-module
verification conditions, and live verification in the editor.

> **Preview status:** the 0.x line still permits breaking changes to the
> generated C# ABI, the `Trulic.Runtime` ABI, and the `trulic.json` schema
> without a migration path.

### Added

- **Single-source versioning from git tags.** MinVer derives every .NET
  assembly/package version from the release tag; the CLI's `--version` and the
  proof-cache `trulicVersion` key read it from assembly metadata, and the
  release workflow stamps the VS Code extension and attaches its `.vsix` to
  the GitHub Release. No hand-maintained version numbers remain. Publishing to
  NuGet.org and the VS Code Marketplace is a separate, human-gated stage:
  it runs only when the drafted GitHub Release is published.

- **Verification benchmark suite** (#324). BenchmarkDotNet coverage for the
  in-process runtime, Z3 proof discharge (cold / warm cache), decimal
  encoding, trace fingerprinting, and the live-verification inner loop —
  all gated by the `--smoke` CI check (#319), which now discovers every
  `[Benchmark]` class automatically. Adds `ExamplesCorpusTests` as the
  permanent `compile verify` gate over `examples/`.

- **Configurable emit namespaces: `namespace` clause + `namespace_prefix`** (#306, ADR-0006).
  - New optional file-level `namespace Acme.Billing.Domain` clause after the
    `module` header, and a project-wide `namespace_prefix` field in
    `trulic.json` — both supply a *prefix* prepended to the module name to
    form the C# emit namespace (`module Refunds` → `Acme.Billing.Domain.Refunds`).
    The prefix never replaces the module name; file-level wins over json and
    they never stack. Imports, `fulfills`, doc-artifact identity, and
    verification grouping keep using the Trulic module name.
  - Extern modules ignore the json prefix — their bundled `impl "…"` C#
    pins the namespace; only their own file-level clause moves them.
  - New diagnostics: `TRULIC4008` (malformed `namespace_prefix`) and
    `TRULIC2045` (cross-module type-name collision within a shared resolved
    emit namespace, reported at every colliding declaration).
  - The source generator now reads `trulic.json` passed as an `AdditionalFile`,
    and the LSP feeds the discovered `trulic.json` into workspace analysis so
    prefix-induced collisions squiggle in the editor, not just in CI.
  - Doc artifact schema `0.7` → `0.8`: optional `module.emitNamespace`,
    present iff the resolved namespace differs from the module name.
  - VS Code: `namespace` keyword highlighting + `namespace_prefix` in the
    `trulic.json` schema.

- **LSP refactoring suite: References, Rename, Move, Extract** (#267).
  - Workspace-wide symbol graph: every definition and reference with usage
    kinds (type position, value position, in pattern, in with-expression, in
    verify, import, tag application, fulfills). The LSP loads all `.trulic`
    files under the workspace root, so refactors see unopened files.
  - `textDocument/references` plus a custom `trulic/references` request that
    returns usage kinds; the VS Code extension ships a "Trulic References"
    tree view grouped by kind. `fulfills` spec IDs are findable (grouped per
    spec) but never renameable.
  - `textDocument/rename` / `prepareRename` across all modules with conflict
    detection and a refusal vocabulary in the new `TRULIC5xxx` range
    (built-ins, outside-workspace-root definitions, fulfills IDs, conflicts,
    invalid names). Module renames also rename the `.trulic` file
    (capability-gated). Applied renames append to `.trulic/renames.json`
    (schema: `docs/spec/rename-manifest.schema.json`); `.trulic/` should be
    gitignored.
  - `trulic.move` executeCommand: moves a top-level declaration (with docs,
    tags, nested examples/verifies) to another or a new module, adjusting
    imports across the workspace; refuses extern targets and import cycles.
  - Extract Type (function check clause -> named type alias with module-wide
    structural matching) and Extract Function (selection -> pure/contextual
    function inferred from capability footprint) via code actions.
  - Snapshot fixture corpus at `samples/refactors/`; 200-module refactoring
    benchmark; usage-guide section "Authoring & Refactoring".

- **Externs are exception-safe via implicit `ExternFault` rejection** (#318).
  Every extern wrapper catches host-side exceptions and rejects with an
  injected `Unexpected` variant instead of propagating, so a faulty host
  implementation cannot crash domain logic.

- **Extern verification boundary** (#315, #280, ADR-0001 appendix).
  - Proofs whose call graph transitively reaches an extern are refused as
    permanently undischargeable: `Unverified` / `ExternTaint` with
    `TRULIC3013`. Doc artifacts surface a per-function `reachesExtern` flag.
  - `verify` and `conjecture` are now legal on externs (test vectors executed
    against the bundled impl); `proof` on an extern is rejected (`TRULIC2043`).
    A public extern with no verify vectors warns with `TRULIC3014`; every
    stdlib `Security` / `Encoding` extern now carries known-answer vectors.
  - `Bytes.Empty` / `Bytes.FromHex` / `Bytes.FromString` compile-time
    constructors (`TRULIC2042` on invalid literals). Declared `Result<T, E>`
    returns are extern-only (`TRULIC2044` elsewhere).

- **Externs are host-implemented, not host-callable — and verified pure** (#307, ADR-0005).
  - `extern module` gains an `impl "…"` clause binding it to its host C#
    implementation file(s), relative to the declaring `.trulic`. The compiler
    emits the wrapper as a `public static partial class` with a partial-method
    declaration per extern; the library author supplies the matching partial
    body, and the C# compiler enforces the binding. A clause on a non-extern
    module is `TRULIC2041`; a clause naming a missing file is `TRULIC3012`.
  - Per-function visibility: a bare `extern` is library-`internal`,
    `public extern` is host-callable.
  - **Purity gate (`TRULIC3011`)** — the verify pipeline ingests the bound C#
    implementations and rejects impure constructs: a curated, embedded
    BannedApiAnalyzers-format denylist (filesystem, network, console, ambient
    clock/locale, randomness, sync-over-async, reflection, interop — matched at
    symbol level for the mixed `System.Security.Cryptography` and `System.IO`
    namespaces) plus a non-symbol complement (`unsafe`/pointer/`stackalloc`/
    `fixed`, mutable static fields). The closed reference set keeps third-party
    calls from resolving. `TRULIC3011` is a fixed-`error` soundness floor — not
    overridable via `trulic.json`.
  - Stdlib `Security`/`Encoding` migrated to the model with pure-BCL companion
    impls; third-party-backed externs (`Argon2id`, `BCrypt`, `MurmurHash3` and
    cousins) trimmed pending the stdlib NuGet-dependency-policy follow-up.
  - Doc artifact schema `0.6` → `0.7`: `module.implPaths` and per-extern
    `function.visibility`.

- **Live verification: instant inner-loop feedback via in-process runner and LSP decorations** (#276).
  - `Trulic.Verification.IncrementalDriver` — warm-state in-process session API
    the LSP scheduler drives. Owns a Roslyn `CSharpCompilation` swapped tree-by-tree
    on edits; consumes pre-parsed `ModuleDecl` deltas from the LSP workspace
    (no double-parsing); publishes one `EntryDescriptor` per verify / proof /
    conjecture carrying tier metadata and the entry's transitive Logic Hash.
  - `Trulic.Lsp.Verification.VerificationScheduler` — tier-aware LSP policy
    seat. Runs Instant-tier entries synchronously, dispatches Fast / Background
    to a bounded worker pool (default `min(8, ProcessorCount - 1)`, configurable
    via `trulic.json`'s `verify.maxParallelSmt`), and cancels in-flight
    discharges whose target's transitive Logic Hash changed on the next edit
    (cancel-by-Logic-Hash-diff). Affected-verify targeting is keyed on #207's
    transitive Logic Hash — the issue body's #42 framing is corrected in the
    resolution comment.
  - `trulic/liveDecorations` custom LSP notification (the single protocol
    extension ADR-0004 introduces) — per-document `(line, column, state)` rows
    carrying the four-state model + Running / Unknown for the pre-result gap.
  - VSCode extension surfaces: inline coloured dots per assertion line
    (green / red / blue / amber by state), CodeLens above each function with
    short state-word form (`verified`, `1 failed`, `running…`,
    `verified · 1 refused`), failure-diagnostic squigglies, and a
    `trulic-verify://` virtual-document side-by-side diff editor for
    failed-assertion `actual` vs `expected` payloads of any size.
  - `Trulic.Verification.WitnessPrettyPrinter` — single rendering of
    `WitnessModel` + `Actual` / `Expected` payloads. Its shipped consumer is
    the IDE diff editor surface; the second intended consumer, #204
    `trulic why`'s terminal output, is deferred with #204. Resolves
    ADR-0003's deferred pretty-printer question.
  - `trulic.json` gains a `verify.maxParallelSmt` knob; the JSON schema in
    `vscode-extension/schemas/` is updated so editors validate the field
    inline.
  - `Trulic.Benchmarks/LspLiveVerificationBenchmarks` — edit-to-decoration
    round-trip benchmarks against `examples/` + `stdlib/` with canonical edit
    shapes mapping 1:1 to acceptance bullets (affected-targeting,
    cache-hit-only, proof-triggered cold SMT) and per-phase diagnostic
    methods. Reports P50 / P95 percentile columns.
  - See [ADR-0004](docs/adr/0004-live-verification-lsp-integration.md).
- **Proof runner: discharge caching, status & committable sidecar** (#207).
  `compile verify` now caches `proof` / `conjecture` discharge results under
  `.trulic/proof-cache/` (gitignored), keyed by `{logicHash, trulicVersion}`
  (ADR-0002): a cache hit skips re-discharge, so editing one function does not
  re-verify the others. `--no-cache` forces a fresh discharge.
  - **Logic Hash** is now populated on every `VerifyEntry` (was `0UL`): a
    transitive xxHash64 over the normalized AST (locations / comments / spec
    blocks stripped), folded across the name-reference closure and the
    capability-defaults fingerprint, via the new `LogicHasher`.
  - **`compile proof status`** lists cached verification state per claim;
    `--stale` shows entries whose logic has drifted from the cache.
  - **`compile proof export-cache`** writes the committable
    `verify/proof-status.json` sidecar (claim → `{target, claimHash, status}`)
    so the verification claim is diff-reviewable; gate CI with
    `git diff --exit-code`.
  - **`compile verify --fail-on failed,unverified,refused`** chooses which
    states fail the build (default `failed,unverified`).
  - Module-VC caching is deferred until the encoder publishes
    `ConsumedSymbols` for safe per-VC keying (ADR-0003); module VCs
    re-discharge each run. The interactive `proof apply` / `@from-proof`
    counter-example workflow is also deferred to a follow-up.
- **Whole-module verification conditions** (#201, ADR-0003). `compile verify`
  discharges module-level contracts via Z3: rejection completeness, invariant
  preservation, check satisfiability, and match exhaustiveness under guards.
  Verified proofs are admitted as axioms (correction 2026-12-06, #1565: the
  runner indexes verified proofs, but no module VC asserts them); encoder
  failures report under the tool-internal `TRULIC8xxx` range.
- **Property-based verification: `proof` and `conjecture` blocks** (#200).
  Quantified claims over a function's input domain — `proof` discharged
  symbolically via Z3, `conjecture` sampled by the in-process interpreter.
- **SMT encoding for `Decimal`** (#268). Decimals encode as `Real` with a
  refusal predicate: operations without an exact Real model (e.g. banker's
  rounding division) refuse discharge (`Refused` / `TRULIC3006`) instead of
  pretending.
- **Unified verification runtime** (`Trulic.Verification`, net10.0) — in-process
  executor for verify blocks. Parses, semantic-analyzes, emits C#, compiles
  with Roslyn, loads the resulting assembly, walks each module's
  `__TrulicVerificationManifest`, and reports four-state outcomes
  (`Verified` / `Failed` / `Unverified` / `Refused`) per assertion.
  See [ADR-0002](docs/adr/0002-unified-verification-runtime.md).
- **`trulic compile verify`** — canonical command driving the runtime; exits
  non-zero on compile errors, failed verifications, or unverified outcomes.
- **TRX / JUnit XML exporters** on `compile verify` (`--logger trx`,
  `--logger junit`) for CI integration. Output paths default to
  `trulic-results.trx` / `trulic-results.xml`; override with `--logger-file`.
- **Trulic.Runtime.Verification** namespace: `IVerificationRunContext`,
  `VerifyEntry`, `VerificationContext` (AsyncLocal-backed ambient context
  for branch instrumentation per #42).
- **`BranchSites` enumerator** — shared single source of truth between
  `ComplexityAnalyzer` (for distinct-trace counting) and the emitter (for
  branch instrumentation in future commits). Aligns with `ComputeTCC` by
  construction so the analyzer's required count is always satisfiable.
- **`verify` blocks inside projections** (#262). A projection may carry
  verify cases that fold an event list from `init` state through the
  handlers and assert the resulting state. Every non-trivial `when` handler
  must be exercised by at least one verify case; trivial passthrough
  handlers are exempt.
- **`verify` blocks inside transitions** (#261, #296). A `transitions` block
  may carry verify cases calling a transition (start state first) with
  equality, pattern, or rejection expectations. Non-trivial entries (any
  check clause or with-update) require a happy-path verify per entry and one
  per declared rejection; pure arrows carry no obligation.
- **Happy-path verification obligation** (#252). Every function must carry at
  least one happy-path verify row (`TRULIC3001`); rejection variants named in
  `rejects` must each be exercised (`TRULIC3002`).

### Changed (breaking)

- **`extern` restricted to dedicated `extern module`** (#284, ADR-0001).
  Extern functions can no longer be declared inside regular modules; they
  live in `extern module` declarations, which cannot contain non-extern
  declarations. Migration: move extern declarations into a dedicated
  `extern module` and import it.

- **TRULIC3005 semantic shift**: `InsufficientHappyPathVerification` →
  `InsufficientHappyPathDistinctTraces`. The obligation moved from "count
  verify rows" to "count distinct execution-trace fingerprints" (#42). At
  analyze time the diagnostic fires when the verify-row count is below
  `RequiredDistinctTraces(func)`; the runtime fires it post-execution when
  `distinct(traceHashes) < required`. Migration: functions with redundant
  same-path verify rows must add rows that exercise different paths.
- **xUnit emission removed.** `<TrulicEmitXUnit>` is not introduced. The
  source generator emits only the unified-runtime manifest. CI workflows
  that ran `dotnet test` on emitted xUnit code must switch to
  `trulic compile verify` (optionally with `--logger trx` / `--logger junit`).
  See the [2026-05-27 amendment to ADR-0002](docs/adr/0002-unified-verification-runtime.md).
- **`compile run` removed.** The command now prints a friendly redirect
  pointing at `compile verify` and exits with code 2.

### Fixed

- Cross-module trait emission: a trait is now emitted exactly once, by its
  declaring module, making it one CLR type across the compilation and
  enabling cross-module trait polymorphism in emitted C# (#324).
- Live verification re-dispatches on spec-block-only edits (verify row,
  proof claim, conjecture); previously decorations silently kept the
  previous outcome (#324).
- Multi-module codegen defects: cross-module qualification, projection
  codegen, and the example corpus compiling end-to-end (#255, #257, #258).
- `.fold` / `.reduce` codegen: lambda un-curried for `Aggregate` (#288).

### Removed

- `XUnitTestEmitter.cs` (and the test/snapshot/benchmark code that exercised
  it). Replaced by `ManifestEmitter.cs`.
- `GeneratedTestExecutionTests.cs` — redundant with the unified runtime's
  in-process execution coverage.

## [0.1.0] - 2026-05-21

First public preview.

> **Preview status:** the generated C# ABI, the `Trulic.Runtime` ABI, and the
> `trulic.json` schema may change before v0.2 without a migration path.

### Added

- Trulic language: `pure` / `contextual` functions, `type` / `shape` / `union` /
  `error` / `trait` / `entity` declarations, `check ... rejects` constraints,
  `match` expressions, `with { }` immutable updates, and `table` expressions.
- `verify` blocks — executable assertions compiled into host-language tests.
- Documentation comments (`///`) preserved into generated artifacts; `//`
  comments emitted as side-channel trivia from the lexer.
- Compiler pipeline: Lexer → Parser → semantic analysis → C# code generation,
  with locked diagnostic-code ranges (`TRULIC1xxx`–`TRULIC3xxx`).
- `Trulic.SourceGenerator` — an `IIncrementalGenerator` that compiles `.trulic`
  files at build time.
- `Trulic.Cli` — `compile run` / `compile check` and `lsp` commands.
- Language server with diagnostics, go-to-definition, hover, completions, and
  document symbols.
- `Trulic.Runtime` — `Option`, `Result`, `TrulicList`, and `TrulicMap` with a
  pinned public ABI.
- VS Code extension: syntax highlighting and language-server integration.
- Generated, always-current documentation emitted from source.

[Unreleased]: https://github.com/trulic/trulic/compare/v0.3.0...HEAD
[0.3.0]: https://github.com/trulic/trulic/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/trulic/trulic/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/trulic/trulic/releases/tag/v0.1.0
