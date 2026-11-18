# Trulic audit: unknown unknowns, ambiguities, logic errors, and developer experience

Date: 2026-09-05. Tool under test: the CLI built from this tree (`0.0.0-alpha.0.49`).

Scope: everything in the repository that is not already named by an open issue. Where an open issue exists but describes the defect too narrowly or wrongly, the finding says so and names the issue.

Each finding carries an evidence tag:

- **[run]** — reproduced by executing the CLI or the language server from this tree; the module shown is the one that ran.
- **[read]** — traced in the source, not executed; the file and line are given.

The **[run]** findings the gates can express are pinned against #979, in the turnstile shape `probes/README.md` prescribes. Every pinned finding below names its own pin where the finding is stated — a probe as `probes/<id>`, a verdict pin in `AuditVerdictPinTests`, an analyzer pin in `TaintAnalyzerTests`, an editor pin in `LiveDecorationsWireTests`, `TrulicReferencesWireTests` or `ConfigSeverityOverrideWireTests`, a parse-level decline as a file under `samples/bad/` gated by `BadSamplesDiagnosticTests` — so a pin that is renamed or retired stops resolving instead of going quiet. Two forms the citation gate reads carry that: a `*Tests` type name and a `probes/<id>` path. A file path outside `probes/` is a plain-text pointer no gate resolves, so where one appears it is paired with a type name that does. Each pin records the current wrong answer and fails when it changes. Zero-width diagnostic ranges were already pinned before this audit, by `DiagnosticsPublisherTests`, and that pin is cited rather than duplicated.

What is NOT pinned, so that no later reader takes an unmeasured finding for a settled one. Every **[read]** finding: traced in the source and not executed, so there is no observed answer to record. The `--fail-on` and empty-input gates, where `Refused_FailOnRefused_ExitsOne`, `Unverified_ExcludedFromFailOn_ExitsZero` and `EmptyWorkspace_ExitsZero` pinned the behaviour of the day as intended, which is the disagreement the remediation plan's Phase 0 settles — and #987 settled it, turning the last two into `Unverified_ExcludedFromFailOnOnly_ExitsZero` and `EmptyWorkspace_ExitsOne_AndNamesTheDirectory`. Everything under "Onboarding and scaffold", which is scaffolded file content no gate reads. Every row of "Specification and documentation contradictions", which is prose about prose. The scaffold's own `compile mutate` run and the rounding-mode scale disagreement, each measured once on the date above and not re-measured since. Among the editor findings, the duplicate diagnostic a body defect publishes on a verify row, and the CLIENT half of the wire mismatch. That last one is unpinned by decision, not by oversight: no test executes `vscode-extension/src/extension.ts`, because it imports `vscode` at module scope and the extension's test setup declares no alias for that module. Phase 5 admits two fixes, and no client-side assertion available today reddens under both. `groupReferences` is a real reader, vscode-free and test-reachable, and feeding it the wire payload does redden under the interface fix — but not under the decoder fix, which is the one Phase 5 has chosen. The assertions that watch the receive path instead — the payload object's shape, a replayed cache write, the receive line read out of the source — redden under a rename or a reformat as readily as under a fix. So each candidate is either partial or noisy, and the seam a whole one would sit on is the decoder Phase 5 creates. The remediation plan's Phase 5 opens by extracting that decoder and pinning it in the same change. Read those as a measurement with a date on it, not as a gate.

## Guarantees that do not hold

These are places where a `Verified`, a clean `compile check`, or a stated language guarantee is wrong. They are ordered by how far the wrong answer travels.

### A proof row assumes a callee's `check` as its own antecedent [run]

The snippets in this record spell `proof` and `conjecture` claims as `verify … forall`, the one spelling since #922.

```trulic
module S1

error RangeError {
  TooSmall
}

pure Guarded(x: Integer): Integer
  rejects RangeError
  check x > 0 rejects RangeError.TooSmall
  verify "v" { (1) == 2 }
  verify "r" { (0) rejects RangeError.TooSmall }
{
  return x + 1;
}

pure Inc(n: Integer): Integer
  verify "v" { (1) == 2 }
  verify "false for every n <= 0" forall (n) where n > -1000 && n < 1000 {
    (n) == if (n > 0) { Guarded(n) } else { 42 }
  }
{
  return n + 1;
}
```

`compile verify` reports the proof `Verified`. For `n = 0` the row states `1 == 42`. The encoder decides `_assumeCalleeChecks` from the enclosing function's body alone (`src/Trulic.Verification/Smt/SmtEncoder.cs:227`), so a call reached while encoding the row's expected side appends the callee's `x > 0` to the assumptions (`SmtEncoder.cs:1121`) and the row's goal antecedent absorbs it (`SmtEncoder.cs:734-748`). The conjecture tier evaluates only the taken branch and reports `Failed`, so the two tiers disagree on one claim; `AuditVerdictPinTests` keeps that differential. Related: none.

### A rejection row that names a bare variant passes on any rejection [run]

```trulic
module S2

error E {
  NotFound
  Forbidden
}

pure F(n: Integer): Integer
  rejects E
  verify "r" {
    (0) rejects NotFound
    (1) rejects Forbidden
  }
  verify "ok" { (2) == 2 }
{
  if (n == 0) { reject E.NotFound; }
  if (n == 1) { reject E.NotFound; }
  return n;
}
```

`F(1)` produces `NotFound`; the row `(1) rejects Forbidden` reports `Verified`, and the run exits 0. `ManifestEmitter.EmitRejectsCheck` type-tests only when `ExtractVariantTypeName` answers, and that helper returns null for an `IdentifierExpr` and for a `ConstructExpr` (`src/Trulic.Compiler/CodeGen/ManifestEmitter.cs:1125-1145`, `:1510-1528`). The dead-member diagnostic (code TRULIC3003) still fires on `Forbidden`, so the contract side notices; the row does not. Pinned by `AuditVerdictPinTests`. Issue #967 says the braced form compares the variant and not the payload. It compares nothing. The positional form `E.V(x)` also ignores its payload. #967 is underspecified.

### A partial destructuring pattern is credited as covering its variant [fixed]

```trulic fails TRULIC2077
module Q3

union Shape {
  Rect(Width: Integer, Height: Integer)
  Circle(R: Integer)
}

pure Area(s: Shape): Integer
  verify "unit" { (Shape.Rect { Width: 1, Height: 1 }) == 1 }
  verify "circle" { (Shape.Circle(2)) == 12 }
  verify "big rect" { (Shape.Rect { Width: 2, Height: 2 }) == 4 }
{
  return match s {
    Rect { Width: 1, Height: 1 } => 1
    Circle(r) => r * r * 3
  };
}
```

Current behavior: TRULIC2077 stops the build before verification; `AuditVerdictPinTests` checks it.

At the audit revision, `compile check` passes. `compile verify` reports the third row `Unverified` with `Non-exhaustive match` thrown at run time. `TransitionAnalyzer.CheckMatchRules` builds the covered set with `ExtractPatternVariantName`, which answers `Rect` for a literal-payload pattern regardless of totality (`src/Trulic.Compiler/Analysis/TransitionAnalyzer.cs:1668-1687`, `:2914-2925`); `MatchArmSubsumption.IsTotalVariantPattern` knows the arm is partial and is not consulted here. Pinned by `AuditVerdictPinTests`. Issues #696 and #688 describe the opposite direction (a complete cover not recognised). Related: none for this direction.

### Calls without the required capabilities [fixed]

```trulic fails TRULIC2119
module Probe.PureCallsContextual

contextual Stamp(s: String): String using [Moment]
  verify "stamp" { ("x") == "x" }
{
  return s;
}

pure Caller(s: String): String
  verify "caller" { ("p") == "p" }
{
  return Stamp(s);
}
```

**Fixed.** `compile check` now refuses the block above as TRULIC2119, which is the code the fence flag re-measures, and `docs/language-reference.md` §4.4 states the rule the code holds. `probes/979-pure-calls-contextual` is `rejected TRULIC2119` and cites #655. The finding as measured: `compile check` passed and emission failed in Roslyn with CS7036 (`no argument for 'moment'`); `CONTEXT.md` said a contextual function "Cannot be called from a pure function" while the reference stated nothing and no diagnostic code named it. The function-call fixes landed in #671 and #993. `TransitionCapabilityThreadingTests` covers transition blocks, including contextual receiver calls; [reference §4.4](../language-reference.md#44-capability-access-in-contextual-functions) states the scope.

### `tag … blocks` cannot express what the reference §9 says it does [run]

The reference (`docs/language-reference.md:5084-5104`) shows `tag Secret blocks [Logging]` stopping a call to a function that `using [Logging]`, and a tag blocking another tag. Three facts:

- `tag Secret blocks [Logging]` does not parse. The parser accepts `blocks` only after `propagates` (`src/Trulic.Compiler/Syntax/Parsing/Parser.Declarations.cs:1070-1077`).
- `Logging` is not a capability; the closed set is `Moment` and `CauseId` (`src/Trulic.Compiler/Analysis/CapabilityPolicy.trulic:16-24`).
- With `tag Secret propagates blocks [Moment]` and a `pure Leak(pwd: @Secret String)` that calls a `contextual` function `using [Moment]`, the taint analyzer reports no containment diagnostic. The capability-call rule in [reference §4.4](../language-reference.md#44-capability-access-in-contextual-functions) rejects the pure caller. `TaintAnalyzer.CheckBlockingViolations` reads only the function's own capability list (`src/Trulic.Compiler/Analysis/TaintAnalyzer.cs:363-387`); there is no call-graph walk and no tag-blocks-tag check. Pinned by `TaintAnalyzerTests`.

A compliance reader trusts a containment rule the compiler cannot state. Related: none.

### Taint does not follow a `with` update [run]

```trulic
module Q4

tag PII propagates

shape User {
  @PII
  Email: String
  Note: String
}

pure Leak(u: User): User
  verify "copy" { (User { Email: "a@b", Note: "" }) is { Note: "a@b" } }
{
  return u with { Note: u.Email };
}
```

No diagnostic. The same flow written as `User { Email: u.Email, Note: u.Email }` draws TRULIC2023. `CheckConstructAssignments` runs for `ConstructExpr` only (`TaintAnalyzer.cs:613-617`); the `WithExpr` case walks values and checks nothing (`:670-683`).

Pinned by `TaintAnalyzerTests`, which pairs the silent `with` against the construction that draws the diagnostic. Taint never walks transition arrows or projection bodies either (`TaintAnalyzer.Analyze` iterates `FunctionDecl` only, `:57-60`) [read]. Related: none.

**Fixed (#1000):** one check answers a construction and a `with` update, so both spellings of the flow above draw TRULIC2023 at their own site, and `docs/language-reference.md` §9.3 states the rule. `TaintAnalyzerTests` keeps the retired pin as the paired assertion and crosses the update with every position a function body gives it; `TaintWithUpdateE2ETests` is the executing twin. The shared binder resolves the updated value's type; `TaintWithUpdateE2ETests` checks constructed and conditional bases, local and imported types, and legal flows. `probes/979-taint-with-update-untyped-base` preserves the conditional-base regression. The `[read]` half stands: a `with` inside a transition arrow still launders taint, which `probes/979-a-with-update-in-a-transition-arrow` now measures, and the remediation plan's Phase 4 owns the walk.

### Defects outside the closed defect set

The reference §3.11 says the defect category "is closed: exactly arithmetic overflow, division by zero, and out-of-bounds indexing".

- `[].reduce(a => b => a + b)` throws `InvalidOperationException: Sequence contains no elements` [run], and the row that reaches it reports `Unverified` with that message; pinned by `AuditVerdictPinTests`, which asserts the message whole. The finding's OTHER half is unpinned: a diagnostic on the unguarded receiver has no code today, so a rule added at Warning would answer part of this finding while the pin stayed green. An Error would still redden it. `.reduce` lowers to `Aggregate` with no seed (`src/Trulic.Compiler/CodeGen/ExpressionEmitter.cs:1978`, `:2327-2333`) and no analyzer guards the receiver. The same exception type is used for `Option.Value`, a non-exhaustive match, and `TrulicText.Of(null)`, so a host cannot tell a defect from a bug.
- `xs.length * 1000000 * 1000000` overflows at Int32 with five elements [run], and the row reports `Unverified`; pinned by `AuditVerdictPinTests`. Every `TrulicString.Length` overload and `TrulicList.Length` return `int` and the emitter wraps arithmetic in `checked` (`ExpressionEmitter.cs:1867`); the spec types `length` as `Integer`. Issue #973 names the CS0029 symptom; it does not say a run-time defect exists today. Fixed by #1083: `length` now lowers to `long`, and `AuditVerdictPinTests.LengthArithmetic_Is64Bit_AndVerifies` asserts the row verifies.
- A conjecture over `Decimal` that overflows aborts the whole run [run]:

```trulic
module S3

pure Pow(a: Decimal): Rational
  verify "v" { (1.0) == 1.0 }
  verify "nonneg" forall (a) where a >= 0.0 {
    (a) >= 0.0
  }
{
  return a * a * a * a * a * a * a * a * a * a * a;
}
```

`compile verify` exits 255 with `Error: Value was either too large or too small for a Decimal.` and prints no table. The sampler catches `SampleRejectedException`, `DefectException` and `InterpreterUnknownException` only (`src/Trulic.Verification/Smt/ConjectureSampler.cs:226-250`). The proof tier records overflow obligations for `IntExpr` only (`SmtExprEncoder.cs:248-256`), so a `proof` over the same body reports `Verified` while the runtime throws [run]. Both halves are pinned by `AuditVerdictPinTests`, in two modules rather than one: with the `proof` and the `conjecture` on the same function the escape happens first and no verdict is recorded at all. Issue #910 asks for a Decimal contract; it does not name the encoder obligation.

### A host bypasses every `check` on a shape or entity [read]

`ShapeEmitter.cs:42-43` emits `public sealed record Name(...)` with public `init` properties. A C# caller writes `order with { Status = OrderStatus.Draft }` past a `never Shipped => Draft`, and constructs any shape without running `Validate()`. The reference §3.6.1 says the guardrails "cannot be bypassed"; that holds for Trulic source only. Issue #974 covers the alias case; the shape and entity case is not filed.

## `compile check` passes, emission fails, or the answer is wrong

The rule these consumers uphold is: if `compile check` passes, the emitted C# compiles. Many instances are already filed (#600 through #976). These are not.

| Finding | Evidence |
|---|---|
| `map.contains(k)` on a `Map<String, Integer>` passes check; Roslyn: `TrulicMap<string, long>` has no `Contains`. The reference §3.9 documents `Map.contains`; the pinned intrinsic table gives `contains` to `List`/`String` only. Pinned by `probes/979-map-contains-passes-check`. | [run] |
| A table row `(> limits.Heavy) => 100` passes check and emits C# syntax faults. `ParseComparisonPattern` reads the operand with `ParsePrimaryAtom`, then the postfix loop attaches `.Heavy` to the whole comparison (`Parser.Expressions.cs:369-378`, `:196-228`). `> f(x)` and `> 5 + 1` mis-parse the same way. The formatter parenthesises on output because its authors know. Pinned by `probes/979-comparison-pattern-swallows-member-access`. | [run] |
| A transition target's payload argument is never scope-checked: `Draft => Cancelled(reasn)` passes check and fails with CS0103. `UndefinedReferenceAnalyzer.AnalyzeStructure` skips `arrow.TargetVariant` (`UndefinedReferenceAnalyzer.cs:376-384`). #712 and #713 are adjacent positions. Pinned by `probes/979-transition-target-payload-unresolved`. | [run] |
| A labelled check whose condition is parenthesised, `check "at-least-18" (value >= 18) …`, passes check with the label parsed as a call head over the condition (`Parser.Declarations.cs:651-653`, `:701-708`). Any label followed by `(` or `-` is lost silently. Pinned by `probes/979-labelled-check-with-parenthesised-condition`. | [run] |
| Fixed by #1172 and #1179: emitted bounded-integer comparisons refuse unrepresentable literals, and target-aware Decimal patterns emit representable integers beyond `ulong`. `IntegerRangeAnalyzerTests` and `LiteralPatternTypingGridTests.ANumericLiteralsRange_AgreesWithRoslyn` remeasure both boundaries. | [run] |
| `verify "x" fulfills("SPEC-1") { … }` was documented (the reference §6.8), highlighted, in the AST and in the JSON schema, while the parser answered TRULIC1001 on it and `VerifyBlock.Fulfills` stayed empty. Fixed by #978: the three verify sites parse the clause, and the bad-sample pin that `BadSamplesDiagnosticTests` locked is retired with it. #746 asks for `fulfills` in `examples/`. | [run] |
| `example Premium("desc") { … }` is documented (the reference §6.8); the grammar highlights `example Name "desc" {`; the parser accepts neither and always passes `null` for the description (`Parser.Declarations.cs:962-967`). | [read] |

## Legal programs the compiler turns away, on codes that cannot be overridden

TRULIC2053 and TRULIC2038 sit in band 2; `trulic.json` cannot demote them. Each of these declined a legal program.

**All three are FIXED (#988).** The snippets below are the audit's originals, and each one now passes `compile check` — the gate on this file re-measures that on every run, so this section states a checked claim rather than a remembered one. Each finding keeps its diagnosis, because the diagnosis is what the fix was aimed at. The three probes moved from `rejected` to `clean` in the same change.

### A short-circuit guard did not reach the right operand [run]

```trulic
module Audit.ShortCircuitGuard

pure Safe(a: Decimal, d: Decimal): Boolean
  verify "the guarded divisor" { (4.0, 2.0) == true }
  verify "the zero divisor" { (4.0, 0.0) == false }
{
  return d != 0.0 && a / d > 1.0;
}
```

TRULIC2053 fired. `DivisionGuardAnalyzer` threaded facts into `match`, `table` and lambda children only; an `&&` in expression position got the outer facts. Pinned by `probes/979-short-circuit-guard-not-threaded`. **Fixed (#988):** a short-circuit operator's left operand now holds entering its right one, and the dual holds for `||`. Issue #885 asked separately for help text naming a remedy an expression position admits; the same change answers it.

### A pattern whose head spells the enclosing function's name was a recursion edge [run]

```trulic
module Audit.PatternHeadSpelling

union Signal {
  Idle
  Ready(Amount: Decimal)
}

pure Ready(s: Signal): Decimal
  verify "the payload variant" { (Signal.Ready(2.0)) == 2.0 }
  verify "the bare variant" { (Signal.Idle) == 0.0 }
{
  return match s {
    Ready(a) => a
    Idle => 0.0
  };
}
```

TRULIC2038 `cycle: Ready → Ready`. `CallGraph.CollectCalleeRefs` descended `arm.Pattern`. `AGENTS.md` states the rule "a pattern is a binder, not a call site"; it was applied to the emits inference and not here. ADR-0030 and `probes/763-a-function-and-a-variant-share-a-spelling` establish the spelling is legal. Pinned by `probes/979-pattern-head-spelled-like-the-function`. **Fixed (#988):** that walk, its construction sibling and the proof-refusal walk's call question all ride `AstWalk.EvaluatedChildren`.

### A verify-row input edge closed a cycle that no execution has [run]

```trulic
module Audit.VerifyRowEdge

pure Double(n: Integer): Integer
  verify "via Half" { (Half(4)) == 4 }
{
  return n * 2;
}

pure Half(n: Integer): Integer
  verify "half" { (4) == 2 }
{
  return (Double(n) / 4 rounded Floor to 0).toIntegerExact();
}
```

TRULIC2038 on both. `CallGraph.CollectFromFunction` put verify-input edges into `Edges` and `RecursionAnalyzer` ran on them; `ExternTaintAnalyzer` restricts to `BodyEdges` for the same reason. The idempotence spelling `it(it(x))` is accepted because there is no `ItExpr` case, so the same claim spelled `F(F(x))` was turned away. Pinned by `probes/979-verify-row-edge-closes-a-cycle`. **Fixed (#988):** the call graph carries no verify-row edges, because a row evaluates its call once against the bodies and every chain it reaches is already in the graph.

## Gates that go green without proving anything

### `--fail-on` replaced the default set [run]

`compile verify --input p1 --fail-on refused` on a tree with one failing row exited 0 and printed `All verifications passed.` The option built the set from the tokens alone; help said `default: failed,unverified` and never said the default was replaced. A CI job that added `--fail-on refused` to be stricter stopped failing on failures. **Fixed (#987):** `--fail-on` adds to the default set, the new `--fail-on-only` replaces it, and both verdicts name every state that occurs outside the failing set.

### Zero inputs was a pass [run]

`compile verify --input empty` printed `All verifications passed.` and exited 0; `compile check` printed `No .trulic files found.` and exited 0. The scaffolded workflow gates on `dotnet trulic compile verify --input domain`, so a renamed or emptied directory was a green gate. The repo's own `dotnet-tests.yml` format-check and coverage steps rest on the same commands [read]. **Fixed (#987):** `compile verify`, `compile check`, `compile format --check` and `compile mutate` exit non-zero on a tree with no `.trulic` file and name the directory, a missing directory takes the same path, and `--allow-empty` is the documented opt-in. One layer in, a tree whose declarations carry no verification still exits 0 — that is legal — but the verdict and the `--logger` artifact now say `0 rows evaluated …` instead of a bare green.

### The mutation ratchet could not see a lost tier [read]

A variant whose stage compile fails is `Unassessed` (`MutationRunner.cs:298-303`); `MutateGateFindings` counted `Indistinguishable` only. A codegen regression that broke every variant's manifest yielded zero findings and exit 0 in all three CI ratchet steps. #752 covers equivalence refusals, not infrastructure loss. **Fixed (#987):** what a run lost is one `MutationLoss` value every output reads, and under a selected gate a dropped variant or an empty assessed denominator exits 4 when the run found nothing else.

### The scaffold's own `compile mutate` derives nothing [run]

`trulic init` writes `pure Double(n: Quantity): Quantity { return n * 2; }`. `compile mutate --input domain` prints an empty table, exit 0, and `Effective oracle: 1 verified verify row(s)`. Since #987 the run also prints `Mutation run derived no variant …`, so the silence is named; the catalog gap itself is unchanged and stays #755's. `*`/`/` swap only over `Decimal × Decimal` and `+`/`-` over scalar numerics (`MutationVariantGenerator.cs:180-186`); an integer `*` never derives a variant, and nothing in the output says so. ADR-0019 states "arithmetic operator swaps" without the restriction. #755 lists v2 gaps and not this one.

### A trailing comma changes a Logic Hash [run]

`Pair { A: a, B: 2 }` and `Pair { A: a, B: 2, }` give `Q7.Mk` hashes `dd75aca41f66a40b` and `62c376181cb0c389`. `LogicHasher.PropertiesOf` filters location and doc-comment types only (`LogicHasher.cs:315-323`); `TrailingComma`, `SubjectExplicit`, `ColonBound` and the other formatting-only AST properties are hashed. Pinned by `AuditLogicHashPinTests`, as the disagreement rather than as the two values: the values are this measurement's result, and Phase 7.6 is scheduled on the disagreement. The formatter round-trips a trailing comma, so `compile format` preserves the drift. Consequences: proof-cache invalidation and `--fail-on-new` firing on a formatting edit.

### Analysis-abort and TRX [run]

`compile verify --logger trx` wrote no file when analysis failed; a CI step that publishes the TRX then failed for a second reason. Pinned by `AuditTrxAbortPinTests`, with the artifact-is-written case beside it as the control. **Fixed (#987):** every abort that is a property of the workspace writes the requested artifact with one `Unverified` entry that both formats count as a failure, so a publisher reads a failing suite; the pin now asserts that, keeping its control. `--coverage`, `--logger-file` and `--write-baseline` do not create parent directories, while `docs/getting-started.md:164` shows `--coverage ./coverage/trulic.xml` [read].

## Onboarding and scaffold

`trulic init` produces a project that cannot complete its own "Next steps" [run]:

1. `dotnet tool restore` and `dotnet build` both fail: nothing is on NuGet (`README.md:205` says so), the scaffold pins `Trulic.SourceGenerator 0.0.0-alpha.0.49` and `trulic.cli` at the same version, and no `nuget.config` or local source is written. `docs/getting-started.md:145-150` documents a pack-and-add-source path that `init` does not follow, and never mentions `init`.
2. `dotnet trulic compile check` is printed without `--input` and fails with `Error: the --input option is required.` (`InitCommand.cs:307`).
3. The summary line reads `Initialized Trulic project initprobe in ..` when run in the current directory.
4. `compile docs` defaults to `./docs-out` relative to the working directory and writes `generatedAt`; the scaffolded `.gitignore` lists neither `docs-out/` nor the churn, and neither `init` nor getting-started passes `--deterministic`, which the repo's own `docs-drift.yml` requires.
5. `CONTEXT.md:122` and ADR-0015 describe `trulic init --pattern <name>`; the command has no such option. `patterns/money.trulic` is copied by hand.

Other adopter-facing facts:

- The default indent is four spaces; `init` scaffolds `Spaces2`; the repository uses two. Copying `examples/` out of the tree and formatting re-indents every file [run].
- `compile format` strips a UTF-8 BOM silently; CRLF is preserved [run].
- Source-generator semantic diagnostics carry no file path (`TrulicGenerator.cs:139`, `:36-52`), so a TRULIC2xxx diagnostic in the IDE cannot be navigated to [read].
- `Trulic.Testing` is documented in ADR-0025 and nowhere an adopter reads; its `.props` flips the referencing project to `OutputType=Exe` [read].
- `docs/getting-started.md:112` adds `trulic.json` as an unconditional `AdditionalFiles` item; the scaffold conditions it on `Exists`. A missing additional file is CS2001 [read].

## Editor tooling

- **Live decorations never render** [run]. The server sends `trulic/liveDecorations` with camelCase field names and the state as the enum's number; `vscode-extension/src/extension.ts:105-137` reads `params.Uri`, `row.Line`, `row.State`, and keys its decoration groups by the state's name. The same holds for `trulic/references` (`references.ts:76-119`). The server end is pinned, by `LiveDecorationsWireTests` and `TrulicReferencesWireTests`, which assert the whole serialized payload of each message, and by `LspWireProvenanceTests`, which takes the live-decorations notification off a real server's output. The camelCase is the server's own serializer, resolved from its container rather than the protocol library's process-global instance, which that container does not resolve. The references payload is licensed at the serializer rather than off the wire — it travels as a response to a client request, which needs a handler the provenance test does not stand up — and the provenance server is the library's default container, not the one `TrulicLanguageServer` configures, which its docstring states as a bound. The client end is not pinned, and the paragraph above says why.
- **`trulic.json` severity overrides are ignored in the editor** [run]. With `"TRULIC3001": "none"`, `compile check` is quiet and the editor still underlines the code at LSP severity 1. `ApplyOverrides` is never called from `src/Trulic.Lsp`. Pinned by `ConfigSeverityOverrideWireTests`, which asserts beside it that the same config run through the loader does drop the diagnostic. **Fixed (#1276):** the publish payload runs every channel's diagnostics through the loader's overrides, as `trulic compile` does, so a silenced code is not published and a lowered one is published at its configured severity. `ConfigSeverityOverrideWireTests` now asserts both, with the same document published without the config as the paired assertion, and `DeadOutcomeLiveTests` pins a coordinator channel.
- **Every diagnostic has a zero-width range** [run] (`DiagnosticsPublisher.cs:28-30` builds `Position(line, col)` twice), and the diagnostic's `Help`, `Label`, `Expected`, `Found` are dropped. Document symbols carry zero-width ranges too. The range half was already pinned by `DiagnosticsPublisherTests` before this audit; the dropped fields are not.
- **A body defect publishes a second diagnostic on the verify row** [run]: TRULIC3010 `verification could not run` at the row for a TRULIC2002 in the body.
- **Folder-mode identity (ADR-0014) is never applied** [read]. `TrulicWorkspace.cs:403` and `IncrementalDriver.cs:254` call `SemanticAnalyzer.Analyze` without paths or config, so every folder-derived import is unresolved in the editor and live verification runs against a module set that cannot resolve.
- **Lexer and parser diagnostics are dropped once a module parses** [read]. `TrulicWorkspace.IsParseDiagnostic` recognises four of eleven syntax codes (`TrulicWorkspace.cs:460-464`).
- **Diagnostics for a dependent file are not republished** [read] after an edit in the file it imports (`TrulicLanguageServer.cs:570`).
- **Closing a tab removes a disk-backed module from the driver mirror** [read] (`LiveVerificationCoordinator.cs:263-276`), so an importer's obligations flip to `Unverified` while the workspace shows no diagnostic.
- **Rename accepts a keyword as the new name** [read] (`RenameEngine.cs:390-419`).
- **The workspace scan has no project scoping** [read]. Opening this repository loads 566 files with `module Probe` declared 71 times; every open file gets TRULIC2060.
- **Trigger-character completion reads text 150 ms stale** [read] (`TrulicLanguageServer.cs:562-569`, `CompletionHandler.cs:56-59`), so `order.` never offers members; intrinsic members are never offered at all.

## Specification and documentation contradictions

These are places where two shipped surfaces disagree. The reference is `docs/language-reference.md` unless named.

| Claim | Where | Contradicted by |
|---|---|---|
| The reference §6.6.3 lists "Dead Contract Member (TRULIC2002)", "Undeclared Rejection (TRULIC2003)", "Incomplete Table Coverage (TRULIC2004)", "Unreachable Table Row (TRULIC2005)", "Non-Exhaustive Table (TRULIC2006)" | `:4389-4407` | `DiagnosticCodes.cs:49-53` assigns 2002–2006 to undefined symbol, duplicate declaration, type mismatch, trait not satisfied, invalid transition state. The real codes are 3003, 3004, 2013, 2014. A `trulic.json` override written from that section silences the wrong rule. |
| "Recursive and mutually-recursive functions are validated by fixed-point analysis" | The reference §7.4, `:4816` | `:2824`, `README.md:230`, TRULIC2038. The same section's only aggregation example uses a two-parameter lambda `(acc, item) => …`, which does not parse [run]; lambdas are unary and `fold` is curried, stated nowhere as a rule. |
| "Newlines are insignificant whitespace inside function body blocks" | `:1801` | `let y = a +\n b;` is `expected an expression, found end of line` [run]. Call arguments, list literals and generic arguments do not accept a newline after the opener (`Parser.cs:1004-1016`). |
| Verifications "translate into host-language tests (for example, xUnit in C#)"; getting-started: "two channels" | `:4062`, `docs/getting-started.md:122`, `:252`, `docs/architecture.md:19` | ADR-0002 `:60-62`, ADR-0016, ADR-0025, `CONTEXT.md:215-217` ("there are three"). |
| Capabilities include "randomness" | `:62`, `:215`, `:2838`, `docs/getting-started.md:11` | `CapabilityPolicy.trulic:16-24`: `Moment`, `CauseId`; `Seed` is withdrawn (ADR-0017). |
| `private` "restricts usage to the current module" | `:72` | No parser case; `private pure F()` is `expected a declaration, found 'private'` [run]. |
| Missing rejection-kind verifications are reported at the lower severity | `docs/usage-guide.md:293` | `ConfigSeverityPolicy.trulic:127` locks TRULIC3002 at the higher one. |
| "No timeline literal encodes at this tier (#828)" | `docs/usage-guide.md:1212-1241` | A proof `where t < "2100-01-01T00:00:00Z"` discharges `Verified` [run]; the reference §6.9.2 `:4574` is right. |
| `now >= trial.ActivatedAt + 30.days` | `docs/usage-guide.md:782`, `:827` | No `.days` member exists; `Duration` has two string spellings (`:994-1015`). |
| Capability parameters are "optional … `DateTimeOffset? moment = null`" | The reference §4.1, `:2862-2871` | ADR-0011, `:2992-2994`, `FacadeEmitter.cs:102-108`: required and non-nullable. |
| The facade answers through `Result<T, ValidationError>` | `docs/architecture.md:41` | `:3004-3012`, `FacadeEmitter.cs:126-132`: `string` or `object`. |
| A proof reaching an extern is turned away at the boundary | The reference §6.9.2, `:4570` | `:2915` and `ProofDischargeEngine.cs:28-35`: `Unverified` with `ExternTaint`, which stops the build. |
| "Division by zero cannot reach runtime" | The reference §3.11, `:2587-2589` | Fixed by #887: the zero rule now reads every shared expression root. |
| Date aliases are allowed as bounded table columns | The reference §4.7.2, `:3074` | `:3103` and `DecisionTableGenerator.cs:131-148` decline date columns. Both mention "enums", which the language does not have (#353). |
| The one `conjecture` example quantifies over `Bytes` | The reference §6.10, `:4639` | `:4649` and `:2914`: `Bytes` and `String` bindings are declined. |
| Replay Tokens "`TRULIC-v1::{ModuleHash}::…`" are a runtime feature | The reference §6.7, `:4469-4479`, `CONTEXT.md:161` | No occurrence in `src/`. Issue #202 asks to promote tokens into fixtures; there is nothing to promote. |
| `Map.contains` | The reference §3.9, `:2313`, `:2516`, `:2524` | Pinned intrinsic table `:2633-2634`; `TrulicMap` has `ContainsKey` only [run]. |
| One built-in error union resolves without import (`ExternFault`) | `docs/usage-guide.md:224` | `:671-672` and `:1101-1102` add `DaylightSavingFault` and `CalendarShiftFault`. |
| `tag Secret blocks [Logging]` | The reference §9, `:5084-5104` | The `tag … blocks` finding above. |
| Table row predicates include `== value` | The reference §4.7.2, `:3077` | `ParseAtom` handles `>= <= > <` only; `(== 5)` does not parse (`Parser.Expressions.cs:369-372`). |
| `Money`, `Quantity`, `Sku`, `Email`, `Weight`, `Length`, `Volume` were reserved built-in names | `:3345` only | Resolved by #693: the names are ordinary domain names and require declarations; `Duration` remains built in. |
| `CONTEXT.md` "Unverified means the claim has not yet been attempted" | `CONTEXT.md:133-134` | ADR-0002 `:79`: runner timeout, "runtime defect inside an assertion body", undischargeable proof. An overflow inside a row reports `Unverified` [run]. #941 is about a different fourth cause. The conjecture tier reports the same defect as `Failed` (the reference §6.10, `:4645`), and `MutationPolicy.trulic:89` reads `Unverified` as distinguishing evidence, so one defect has three meanings across tiers [read]. |
| The reference §9.4: "the analysis over-approximates, so it can prove absence but never presence" as the reason `not tagged` is documentation only | `:5162` | An over-approximating analysis proves absence, which is what `not tagged` asks. As written the reader cannot tell whether `not tagged` ever fails; `TaintAnalyzer.cs:395-398` checks the positive claim only. |

Smaller drift, listed for the sweep: ADR-0003 `:98-101` lists `isEmpty`, `first`, `last`, `append`, `prepend` as encoded intrinsics that do not exist (#902 exists because `last` does not); `CONTEXT.md:208` presents nine types as "the pinned public surface" where `PublicAPI.Unshipped.txt` pins 33; `:1706` and `:4786` show two positional payload fields, which ADR-0013 forbids; `:4081` shows a map literal without the head ADR-0027 requires; `:4820` says tooling "MAY support `emits *`" with no parser support; `Token.cs:190` reserves `and`, `or`, `private`, and the rounding-mode names, so `union Side { Home, Away }` and `shape Room { Floor: Integer }` fail with "names start with an uppercase letter" [read]; `docs/language-reference.md:578-584` lists only `Option`/`Result`/`List`/`Map`/`Some`/`None`/`foreach` as reserved.

## Runtime semantics a rule author would not expect

- **Rounding modes disagree on result scale, and `.text` shows it** [run]. `2.004 / 1 rounded HalfUp to 2` renders `2.00`; `2.009 / 1 rounded Truncate to 2` renders `2`. `1.0 == 1.00` is true and `(1.0).text + " " + (1.00).text` is `"1.0 1.00"`. The reference §3.1.3 says no domain operation observes scale; `.text` is a domain operation, so a pure `String`-returning function is not a function of value equality. `TrulicMath.cs:104-105` versus `:281-305`. #910 asks for a Decimal contract and does not name this.
- **Entity `==` in a verify row compares identity only** [run]. `(Order { Id: X, Total: 1 }) == Order { Id: X, Total: 999 }` reports `Verified`; pinned by `AuditVerdictPinTests`. ADR-0021 makes the comparison by design; a row author who meant the fields gets no diagnostic (the trait rule TRULIC2079 does not reach entities).
- **A failing `is { … }` row prints no values** [run]: `expected <pattern> / actual mismatch at Total`, where the `==` form prints both sides. `values:` prints strings unquoted.
- **Shape `Validate()` accumulates and drops the declared variant** [read]. `ShapeEmitter.cs:126-133` adds every failed check's `Because` string; the reference §3.6 says checks "stop at the first failure. Only one error is reported", and the declared variant never reaches the host.
- **Boundary parser accepts thousands separators** [read]. `ParserEmitter.cs:1031` uses `NumberStyles.Number`, so `"12,50"` parses as `1250`; `TryInt`/`TryLong` use `NumberStyles.Integer`.
- **`Bytes` renders hex and parses base64** [read] (`TrulicBytes.cs:229`, `ParserEmitter.cs:1165-1175`); hex text with length ≡ 0 mod 4 parses to different bytes. The reference §3.1.2 promises `.text` round-trips every literal spelling.
- **A facade throws on a null host string** [read] where the reference §4.6 promises "never a throw" (`TrulicString.cs:25` under `Validate`).
- **The alias conversion interpolates the raw value into the exception** [read] (`TypeEmitter.cs`: `Value '{value}' is not a valid {name}`); a `Password` alias leaks its value, and aliases carry no tags to redact by.
- **Map boundary parser collapses keys equal after NFC** [read] (`ParserEmitter.cs:432`, last wins) where the literal constructor declines duplicates (`TrulicMap.cs:107-113`).
- **`Date`/`Time` boundaries project a `DateTimeOffset` through UTC** [read] (`ParserEmitter.cs:1146`, `:1156`), so `2026-01-01T23:30:00-05:00` binds `2026-01-02`; the reference §3.1 says `.in(zone)` is the only projection.
- **`Zone.Project` clamps at the `DateTime` range edge** [read] instead of throwing; pre-1970 offset lookup truncates where label lookup floors (`Zone.cs`).
- **The conjecture seed is documented as module+function+block and is actually the claim key** [read] (`ProofConjectureDispatcher.cs:256-258`), so any body edit reshuffles the sample stream; there is no `--seed` and no case-count option; integers are drawn from `{0, ±1, MIN, MAX}` and `[-1024, 1024]` only (`ConjectureSampler.cs:442-458`).
- **`ComputeTableComplexity` collapses every construction result into one bucket** [read] (`ComplexityAnalyzer.cs:379-392`), so a three-outcome `table` over `Discount { Pct: … }` values needs one row.

## Diagnostics and messages

- Two files declaring `module Probe.Dup` report TRULIC2060 twice, both at `B.trulic(1,1)`; `A.trulic` is never pointed at [run]. `CompileCheckCommand` maps diagnostics to files by module name, last wins (`CompileCheckCommand.cs:147-161`); the comment at `SemanticAnalyzer.cs:119-136` says both files are flagged "so both files point the author at the clash".
- Config diagnostics (codes TRULIC4002, TRULIC4005, TRULIC4006) print and are not counted: four lines, then `Check passed: 1 file(s), 0 warning(s)` [run].
- `%` reports `Unexpected character '%' (U+0025)` with no help; the reference `:3657` documents the remainder spelling [run].
- `(acc, x) => …` reports `expected ')' to close the parenthesized expression, found ','` with no hint that lambdas are unary [run].
- `verify` placed after the body reports `expected a declaration, found 'verify'` with no help and the block is skipped [read] (`Parser.cs:493-496`).
- Member-level recovery starts at depth zero at the failure point, so one fault inside a nested `transitions` block closes the shape early and a second diagnostic lands on valid code [read] (`Parser.cs:470-491`). #742 attributes the cascade to a `///` inside `transitions`; the cascade is the recovery model and fires for any nested fault. #742 is underspecified.
- `ContractValidator` reports closed-set violations and missing rejection rows at the function header, while the transition variant points at the clause [read] (`ContractValidator.cs:710-717`, `:538-543`, `:124-128`).
- A `rationale { … }` body with an unbalanced `"` reports `Unterminated string literal` [read] (`Lexer.cs:686-712`).
- `compile format` declines a file with a same-line comment on a table row, match arm, verify row or transition arrow, with code TRULIC9002 [run]. The decline is correct; the consequence is that such files cannot be formatted, and #754 (a comment moved out of a `verify` block) is one instance of the missing `TakeTrailing` calls in `DocBuilder` (`DocBuilder.Expressions.cs`).
- `src/Trulic.Compiler/Analysis/ModuleIdentityResolver.cs` contains a raw NUL byte inside a string literal (offset 5745, `parent + "\0" + key`). `git` treats the file as binary (`numstat` prints `-  -`), so diffs, `grep`, and review tooling are blind to it [run].

## Tracker and corpus hygiene

- Thirteen `invariant-violation` probes cite closed issues: `592-*` (#592), `763-*` and `839-a-qualified-brace-form-…` (#763, closed as an umbrella with one of eight sub-issues done), `794-time-literal-in-pattern-position` (#794), `796-*` (#796). `ProbeCorpusTests.Probe_ManifestNamesAnIssue` checks only the `#\d+` shape [read].
- #794 closed with the acceptance "a literal pattern over each of the four types compiles"; its own probe says `invariant-violation CS0246` [read]. #794 is wrong.
- Probes for #652, #655 and #725 are already `clean` while the issues stay open [read].
- Four `961-*` probes cite a PR where issues #969, #856 and #810 now exist [read].
- `OperandTypeGridTests.cs:102-104` types a decline as a `Defect` against closed #789 [read].
- The probe turnstile has no status for a runtime defect: `716-*` remains
  `clean` [read]. The `739-*` probes now reject undeclared members with
  `TRULIC2123`.
- `samples/bad` accepts parse failures only (`BadSamplesDiagnosticTests.cs:51-58`), while `AGENTS.md:142` routes every must-fail program there [read].
- The purity denylist bans `CultureInfo.CurrentCulture` and the current-culture comparers, and not the overloads that read them: `string.ToLower()`, `string.Compare(a, b)`, `StartsWith(string)`, numeric `ToString()`/`Parse(string)`, `string.Normalize()` [read] (`BannedSymbols.txt:91-104`). An extern `s.ToLower()` passes the purity gate and answers differently under `tr-TR`.
- Stdlib externs throw on inputs their signatures admit and the `///` says nothing: `checked((int)iterations)` in `Security.impl.cs:50-51`; `Pbkdf2` with `iterations < 1`; `ToUtf8` on an unpaired surrogate where `Encoding.trulic:61` says "All valid Unicode strings can be encoded" [read].
- `Digests.public.txt` locks the alias name and not the `== 32` length check that is its whole guarantee [read].
- `examples/` has zero uses of `Duration`, `DateTime`, `Zone`, `CalendarDuration`, `DayOfWeek`, `Int32`, `implement`, a `when` guard, or `Bytes.FromHex` [read]; #745 and #746 cover collections and `fulfills`.

## Open issues this audit found underspecified or wrong

| Issue | What the issue says | What the audit found |
|---|---|---|
| #655 | Contextual-to-contextual threading (CS7036) | Function-call cases are covered by `ContextualCapabilityThreadingTests`; transition-block cases by `TransitionCapabilityThreadingTests`. Reference §4.4 states the diagnostic scope. |
| #967 | `rejects E.V { … }` compares the variant only | The braced form and the bare form compare nothing. |
| #973 | `.length` typed `int` in a lambda (CS0029) | `.length` arithmetic overflows at Int32 at run time today. |
| #974 | A constrained alias bypasses its `check` from C# | Every shape and entity does the same through the public record constructor and `with`. |
| #755 | v2 mutation catalog gaps | Integer `*` and `/` derive no variant in v1. |
| #742 | A `///` inside `transitions` cascades | Any nested fault cascades; the recovery model is the cause. |
| #754 | Formatter moves a comment out of `verify` | Same-line comments on rows and arms are declined as lossy; the mechanism is the missing `TakeTrailing` calls. |
| #941 | ADR-0002 lacks a fourth `unverified` cause | `CONTEXT.md` contradicts the first three, and a defect has three meanings across tiers. |
| #910 | `Decimal` has no stated meaning | Rounding modes disagree on scale; the proof tier carries no overflow obligation for `Decimal`; the sampler crashes on it. |
| #202 | Promote Replay Tokens into fixtures | Replay Tokens do not exist in `src/`. |
| #794 (closed) | Time literal patterns compile | Its probe says CS0246. |
| #652, #725 | Open | Their probes are `clean`. |
| #885 | TRULIC2053 help text | The rule declines `d != 0.0 && a / d > 1.0` outright. |
| #712, #713 | Unresolved names in verify rows and rejection targets | A transition target's payload argument is a third unchecked position. |
| #676, #1179 | Signed minima and large Decimal pattern literals | `TableCellTypingGridTests` and `LiteralPatternTypingGridTests.ANumericLiteralsRange_AgreesWithRoslyn` remeasure the repaired forms. |

## Not reproduced

- The verification audit's claim that a module VC reports `Unverified (DischargeDeferred)` for every overlapping `check` and stops the build did not reproduce on a shape with one `check` and a `with` update; `compile verify` passed. The claim may depend on `transitions`.
- The analysis audit's old module-order concern no longer applies. `IntegerRangeAnalyzer` resolves aliases by bound declaration identity (#1172).
- The parser audit's claim that the formatter deletes same-line comments is wrong: the formatter declines with TRULIC9002.
