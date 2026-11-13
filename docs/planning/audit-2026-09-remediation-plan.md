# Remediation plan for the 2026-09 audit

Companion to `unknown-unknowns-audit-2026-09.md` and umbrella #979. The audit lists about ninety findings. This plan does not work through them one by one. It groups them by the decision that produced each wrong answer, orders the groups by how far the wrong answer travels, and names what "done" is for each. A group is done when its pins under #979 are retired and its own issue is closed. "Retired" is not one motion. A test pin is retired by asserting the corrected answer; a probe is not, because `probes/README.md` removes a probe only when the construct it exercises is removed. The `979-*` probes are therefore RE-CITED rather than deleted: the fix flips the manifest's status and rewrites its `issue:` line to the issue that fixed it. A probe left citing #979 after #979 closes is the hazard `probes/README.md` names — a probe pointing at an issue the corpus expects it to flip against, which it never will.

Sizes: **S** is one focused pull request, **M** is a few days with a new test surface, **L** is an owner-level change with its own design note.

## Phase 0. Stop the gates from lying (S, one pull request)

Every later phase is measured through CI. These four facts make a red tree read green, so they go first.

1. `compile verify --fail-on` adds to the default set instead of replacing it, or its help says it replaces it. Pick one; the audit recommends adding, with `--fail-on none` as the explicit opt-out.
2. `compile verify` and `compile check` exit non-zero on zero input files unless `--allow-empty` is passed. Update `EmptyWorkspace_ExitsZero` to assert the new contract and the flag.
3. `compile mutate --fail-on-new` fails when any variant is `Unassessed`, because a lost tier is not a clean measurement.
4. `--logger trx` writes a file that carries the analysis failure when the run aborts, so a CI publisher sees a failed suite instead of no suite.

Done means: the scaffolded `trulic-verify.yml` cannot be green on an empty or unparsable domain.

## Phase 1. Verdicts that are wrong (M each, four pull requests)

A wrong `Verified` is the worst thing this toolchain can produce. Each item retires the pin or pins it names in `AuditVerdictPinTests`; the four items below cover five of that class's eight pins, and "Done means" at the end of the phase says which.

1. **Callee checks assumed inside a row.** `SmtEncoder` decides `_assumeCalleeChecks` from the enclosing body; a call inside the row's own expression inherits the assumption. Decide the assumption per call site from the path that reaches it, or decline to assume for calls that appear inside a row expression. Add the proof-versus-conjecture differential as a permanent test: the two tiers must agree on every corpus claim.
2. **Rejection rows that compare nothing.** `EmitRejectsCheck` type-tests only a qualified spelling. Resolve every spelling (bare, qualified, positional, braced) through the same owner the analyzer uses for `rejects`, compare the payload where one is written, and fold #967 into this.
3. **Partial patterns credited as coverage.** `CheckMatchRules` asks `ExtractPatternVariantName`; make it ask `MatchArmSubsumption.CoveredVariants`, the owner of what an arm set covers. Fold #696 and #688's opposite direction into the same change so both directions are measured by one grid.
4. **Decimal overflow.** Make the sampler seam TOTAL rather than adding one more catch: a defect exception becomes a `Failed` row with the defect named, any other host exception becomes an `Unverified` row carrying that exception's message, and no exception raised by a sample leaves the run. The current catch list is a denylist of three types that has already missed one; the next host exception escapes the same way and no pin would exist for it. Beside that, the encoder either records an overflow obligation for `Real` arithmetic or declines the claim — a `proof` reporting `Verified` over a body the runtime cannot evaluate is the wrong verdict, and it survives the sampler fix untouched. Decide under #910, which asks for the Decimal contract.

A fifth wrong verdict was measured while item 3 was built, and it has no item here yet. A bare name in a match arm's FIELD position always binds, even when it names a variant of that field's union: `match o { Wrap { V: X } => 1  Empty => 0 }` passes `compile check`, compiles, and answers `Wrap(Y)` with arm 1 — and `compile verify` reports `Verified` for a row asserting that answer. The fix is not Phase 2's. That phase's convergence gate fires when an analyzer reaches one member of a co-lowered kind class and not the rest, and here the analyzer and the emitter agree exactly: both read the name as a binder. What is wrong sits above both, in what one syntax MEANS at two depths, and the qualified spelling that would mean "constrain" does not compile (CS9135) — so the two must be settled together or the construct still has no working form. `MatchCoverageAgreementGridTests`' four `NestedUnionBare` cells are the committed evidence, citing PR #990 until this has a number.

Done means: each of the four items above flips the pin or pins it names in `AuditVerdictPinTests` — item 4 owns both Decimal pins — and replaces each with the corrected assertion. Five of the eight pins in that class go that way. Of the other three, `.length` was retired by #1083; entity `==` and `[].reduce` are on no phase in this plan and stay until one claims them, and the class's positive controls are not pins and stay regardless. Deleting the class wholesale is the motion its own docstring names as the failure mode.

## Phase 2. One binder, every consumer (L, the umbrella #689 to #694)

Most "passes check, fails Roslyn" findings, filed and unfiled, share one cause: each analyzer re-reads the program and misses a node kind the others handle. The instance fixes below are cheap and should land, but the gate that stops the next batch is the mechanism at the end.

Instance fixes (S each):

- **#655 capability calls:** function forwarding and missing-capability diagnostics landed in #671 and #993. Transition blocks use the same declared-capability rule, including `self` and trait receiver calls. `ContextualCapabilityThreadingTests` and `TransitionCapabilityThreadingTests` check the scope described in [the language reference §4.4](../language-reference.md#44-capability-access-in-contextual-functions). The retained transition probes now cite #655.
- `UndefinedReferenceAnalyzer` walks transition target payload arguments (`probes/979-transition-target-payload-unresolved`).
- Intrinsic member names are checked against the receiver type, so `map.add` is a diagnostic; #810 is the same defect on `String`. `map.contains(key)` is NOT, because a map's ELEMENT is an entry and the host resolves `contains` over one — separating the two reads the ARGUMENT, which this rule does not.
- The parser reads a comparison pattern's operand as a full postfix expression, and a labelled check whose condition starts with `(` keeps its label.
- Taint checks `with` updates the way it checks constructions, and follows the call graph so `tag … blocks` states the containment rule the reference §9 shows. If neither is scheduled, mark taint experimental in the reference so no compliance reader relies on it.

Mechanism (one pull request, not L): **partly answered by #1045, and still open.**

#1045 ships the convergence half as `CoLoweredKindConvergenceTests`. From emitter IL it derives the CO-LOWERED KIND CLASSES — the node kinds one dispatch method's cases reach one witness through, where a case is the blocks its type test dominates and the witness boundary is pinned by `CoLoweredKindConvergenceTests.Witnesses_ExcludeOnlyProvenLocationUse` — and crosses them against the node kinds each analyzer type-tests. The rule it holds is *no analyzer loses a member of a co-lowered kind class*: six classes, 43 crossings baselined against #690, #970 and #1036 in both directions, and a class grows the day an emitter lowers a new kind through an existing witness. That is a NECESSARY condition on an analyzer's coverage and not a sufficient one, which is why it is not the mechanism this item asked for.

Three measurements say what is left, and the owner should read them before treating the item as done.

1. **The gate would have gone red on none of the five instance defects.** #993 added a rule that did not exist; #994's walk missed a POSITION; #995 and #1000 each reached the kind and decided the wrong thing about it; #996 is a parser fix. Three shapes, and this gate measures a fourth.
2. **The two example pairs this paragraph used to name are not classes.** A comparison pattern has no node kind of its own — #996 fixed it in the parser. A construction and its `with` update do meet, at `EmitCoerced`, and the definition declines to call that a class because `EmitCoerced` re-decides the kind itself; the statement is about the definition, not about the emitters.
3. **The successors are two, and they are different kinds of work.** The **position axis**: `BindingWalkConvergenceTests.EveryAstEdgeAnEmitterLowers_IsReachableFromTheBinderRoots` already computes the AST positions the emitters read and differences them against the binder. Pointed at each ANALYZER instead it would reach #994's defect, because at `8184c8c` `UndefinedReferenceAnalyzer.AnalyzeStructure` read `arrow.Checks` and `arrow.WithUpdates` and never `arrow.TargetVariant`, which `EntityEmitter` and `DocumentationJsonEmitter` both read. That is a PREDICTION: no gate is pointed at each analyzer today and nobody has run one. No `CodeGen` method type-tests `TransitionArrow` at all, so that position is outside #1045's population by construction rather than by accident. The **behavioural axis**: a metamorphic corpus pin — *a construction and the `with` update producing the same value yield the same diagnostics* — is what reaches the #1000 shape, and no IL axis does. Neither is scheduled.

Per-analyzer contracts — a declared statement of what each analyzer covers, checked against what its code reaches — are DEFERRED. They need a contract per analyzer written by hand, which is the shape that ages into a list nobody updates, and the convergence half above is cheaper than one.

Done means: the "emits CSnnnn" family stops growing, measured by filings against closures over two months.

## Phase 3. Legal programs turned away (S, one pull request)

Three rules refuse ordinary code on codes `trulic.json` cannot demote. Each is a small change to an owner plus the probe flip.

- `DivisionGuardAnalyzer` threads a fact established by the left operand of `&&` into the right operand, and the dual for `||`.
- `CallGraph.CollectCalleeRefs` rides `AstWalk.EvaluatedChildren`, so a pattern head is a binder and not a call.
- `RecursionAnalyzer` runs on `BodyEdges`, as `ExternTaintAnalyzer` already does, so a verify-row input cannot close a cycle.

## Phase 4. Say only what ships (M, one sweep)

The reference and CONTEXT.md document seven things the compiler does not have: `private`, `verify … fulfills(…)`, `example Name("desc")`, `tag X blocks [Y]` as written, Replay Tokens, randomness as a capability, `init --pattern`. `Map.contains` was an eighth; #810's fix made the reference's receiver column generated and §3.9.6 now says what a map carries `contains` for, and that a KEY test is `containsKey`. The §6.6.3 code table names the wrong codes for five rules, and §7.4 shows recursion and a two-parameter lambda. ADR-0017's policy already forbids this; the sweep applies it.

- Remove or move each unimplemented feature to a clearly marked "not yet" appendix. Two of them, `fulfills` on a verify block and `example` descriptions, could instead be implemented cheaply — the AST and the doc artifact already carry the fields, and #746 asks for `fulfills` in `examples/`. That choice is OPEN and belongs to the owner, because it contradicts the freeze this document states below: they are two new parser productions landing ahead of the gate built to stop the "check passes, Roslyn fails" family. Nothing in this phase decides it; see "What not to do during these phases".
- Correct the §6.6.3 table from `DiagnosticCodes.cs` and cite the generated `docs/diagnostic-codes.md` instead of restating.
- Add a ratchet: count `trulic ignore` fences in `docs/` and fail when the count rises. An ignored fence is debt, and the count is the only thing that notices it growing.
- Resolve the CONTEXT.md versus ADR-0002 definition of `Unverified`, then decide whether a defect inside a row is `Unverified` or `Failed` across all three tiers. One answer, stated once.

## Phase 5. The editor tells the truth (M, two pull requests)

- Wire: add explicit JSON property names to `LiveDecorationsParams` and `LiveDecoration`, or change the extension to read camelCase, and keep `LiveDecorationsWireTests` and `TrulicReferencesWireTests` as the contract. Open by extracting the extension's decoder — the step that turns a received payload into the model its readers take — and pin it in the same change: today there is no such seam, nothing on the client side executes `extension.ts`, and every test a fix could be measured by is one this phase creates.
- Parity with the CLI: the language server applies `trulic.json` overrides, keeps every parser diagnostic, republishes dependents after an edit, and passes paths and config into `SemanticAnalyzer.Analyze` so folder-mode identity works.
- Ranges carry the diagnostic's length, and `Help` reaches the editor.

## Phase 6. Make the scaffold work (S)

`trulic init` writes a project that cannot restore or build. Until packages are published, scaffold a `nuget.config` pointing at a local packed source, or stop pinning versions and print the getting-started pack command as step one. Fix the `compile check` line, the `in ..` summary, and the docs default output.

## Phase 7. Mutation that produces signal (M, after phases 1, 2 and 4)

Phase 4's fourth bullet is a dependency, not a nicety. `MutationPolicy.trulic:89` reads `Unverified` as distinguishing evidence, and the audit records that `Unverified` carries three meanings across the tiers. Every ratchet decision below is otherwise taken in a vocabulary this plan admits is ambiguous, and re-baselining after Phase 4 lands would redo the work.

In this order, because each step without the one before it adds noise:

1. Rows can target a constrained alias (#753), so alias checks stop being permanent "no oracle" lines.
2. Equivalence refusal is fixed (#752), so a wider catalog does not widen the noise.
3. Integer `*` and `+` swaps that keep the type join the catalog; the scaffold's own sample then yields a variant.
4. #755's argument transposition and union-variant substitution, then guard deletion.
5. Oracle self-test: for each `rejects X` row derive a variant that must fail it, and report a row that stays green as a broken oracle rather than a weak one. This is the one mutation that would have caught a verdict bug.
6. The Logic Hash ignores formatting-only AST properties, so the ratchet stops firing on a trailing comma.

## What not to do during these phases

Do not add language surface. Issues #917 to #921 (pipe, tuples, `foreach`, `List.range`, `Map.entries`), the docs site (#165), the sample app (#273) and Visual Studio support (#727) each multiply against every consumer in Phase 2. Every new construct before the convergence gate lands is another batch of the same findings.

One case is OPEN against this rule and the owner decides it: Phase 4's `fulfills` and `example` descriptions. Documented, highlighted, already in the AST and the doc artifact, and cheap — and still two new parser productions ahead of the gate. This document does not settle it in either direction.

## The lingering idea

**Bind once, and let no consumer see text.** Today the parser produces an AST, a dozen analyzers each walk it with their own scope and typing, and the emitters lower the same AST by spelling. The audit's largest bucket, the tracker's largest family, and most of AGENTS.md's hard-won rules exist because those walks disagree. The binder in `Analysis/Binding` is the beginning of the fix: it already owns scope, guards and declared types. The idea is to finish the motion. Analysis produces a bound program in which every name is resolved to a declaration, every expression carries its type, and every call head is one of the five constructs ADR-0030 names. Emitters consume the bound program and cannot reach the AST. A node the binder could not bind is a diagnostic, never a lowering.

What it buys: the check/emit invariant becomes true by construction rather than by completeness. The "emits CSnnnn" family, about a hundred issues open and closed, collapses into one diagnostic: "the binder declined here". The convergence gate in Phase 2 becomes unnecessary because there is one walk. Analyzers that today guess types (#857, #856, #578) read them. The LSP, the formatter's parenthesisation rules and the mutation generator's type-preservation check all read the same answer.

What it costs: it is the largest change the compiler has taken, and it invalidates the stage-0 bootstrap snapshot and every golden that pins emitted text. It does not need to land at once. The way in is a ratchet: a count of AST node kinds an emitter still reads directly, asserted to fall on every merge, with the binder growing one node kind at a time. Each step is a normal pull request; the count is what keeps the direction.

The reason it lingers rather than leads: Phases 0, 1 and 3 are days of work each and make the tree honest now. The bind-once change is months, and doing it on a tree whose gates can be green on an empty directory would hide its own regressions.
