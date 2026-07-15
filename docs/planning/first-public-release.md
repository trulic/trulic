# First Public Release Plan

> Status: proposal, 2026-07-13. Issue references reflect the open-issue set on that date.

## Definition of "first public release"

Everything so far (v0.1.0, v0.2.0) has been an internal prerelease: the repository is
private and no artifact has been published to NuGet.org or the VS Code Marketplace.
The first public release is the moment strangers can — and are invited to — install
the toolchain:

1. The repository is public.
2. `Trulic.Cli`, `Trulic.Runtime`, `Trulic.SourceGenerator` are on NuGet.org.
3. The VS Code extension is on the Marketplace.
4. A newcomer can go from `dotnet tool install` to a verified module in under 30 minutes
   using only public docs.
5. The release is announced with a clear positioning statement.

The 0.x preview banner (breaking changes permitted) **stays**. Public ≠ stable. What
public *does* require is that the things the README promises are true, because the
entire pitch is trust: a verification language whose verifier lies, or whose compiler
emits uncompilable C# for valid input, loses its audience permanently on first contact.

**Release vehicle:** finish the in-flight v0.3 milestone (#312), then run a dedicated
**v0.4 — first public release** milestone containing the launch-blocker set below.
Tag `v0.4.0`, publish via the existing release.yml → publish.yml pipeline, flip the
repo public, announce.

---

## Guiding triage rule

An open issue blocks launch if and only if it makes one of these four sentences false:

- **T1 — "Verified means verified."** No false `Verified`, no false `Failed`, no
  cached wrong verdicts.
- **T2 — "Valid Trulic compiles."** Accepted source never produces uncompilable or
  semantically wrong C#, and enforcement (obligations, taint, forbidden transitions)
  cannot be silently bypassed.
- **T3 — "The docs tell the truth."** Nothing documented as shipped is unimplemented;
  nothing shipped contradicts the spec.
- **T4 — "The first 30 minutes work."** Install, init, compile, verify, edit in
  VS Code — no broken config handling, no data-corrupting refactors, no dead docs links.

Everything else — ergonomics, deferred features, performance, `post-1.0` contracts —
is explicitly not a launch blocker.

---

## Workstream 1 — Verifier trust (T1)

The soundness set. These are the highest-stakes issues in the tracker: each one is a
way the verifier can assert something false.

| Issue | Why it blocks |
|---|---|
| #499 | Proof/conjecture discharge ignores function `check` preconditions — spurious `Failed` with counter-examples the function rejects, **and the false verdict is cached**. |
| #458 | Module VCs and proof envelopes ignore cross-module context and refined-alias checks — false verdicts in both directions. |
| #457 | SMT / sampler / runtime disagree on the integer model. Scoped by the options analysis on the issue: keep ADR-0008's two-model split, extend `ProofRefusalPredicate` with an overflow-freedom side-condition (discharged over ℤ, refuse on failure/unknown), widen the sampler's boundary set to full width, and amend ADR-0008 so `Verified` = total. Not open-ended — the lean (option b) is recorded on the issue. |
| #500 | Check-satisfiability VC reports uninhabited types as `Verified`. |
| #459 | Rejection-completeness `Verified` is a syntactic-presence check presented as an existence proof — either strengthen it or relabel the outcome honestly. |

Should-fix in the same pass (cache/driver correctness, cheap while in the area):
#427 (phantom stale proof-cache entries across processes), #426 (Phase E results not
filtered to requested keys), #482 (failure-output DX: cancellation recorded as
`Unverified`, cache filename collisions).

## Workstream 2 — Valid Trulic compiles (T2, codegen)

Every known "accepted source → broken C#" defect must be closed; each one is a
first-session showstopper for an evaluator.

| Issue | Why it blocks |
|---|---|
| #465, #502 | Two rounds of "codegen emits uncompilable C# for valid inputs" (keyword bindings, `with` grouping, empty list literal, projection `reject`, …). |
| #501 | Verify-manifest and facade emitters are DomainOutcome-unaware — verify rows on emitting functions are uncompilable or always-fail. |
| #463 | SemanticAnalyzer accepts invalid programs that only fail in generated C# — errors must surface in Trulic terms, not as Roslyn errors in generated code. |
| #495 | Same-line `with { … }` on a transition arrow parses as expression suffix — dual AST by line break, TRULIC3001 bypass, uncompilable C#. |
| #471 | Emitted date parsing / runtime `ToString` / verify traces are machine-locale-dependent — verification results differ by machine. |
| #452 | Codegen injects `UtcNow`/`NewGuid()`/`0UL` defaults for omitted capabilities — non-deterministic values manufactured inside the deterministic kernel, and an ABI change that gets harder after adoption. Host wrapper owns defaults. |
| #359 | `rounded … to 0` hardcodes a 64-bit cast, breaking Int32-typed result contexts. |
| #503 | Mermaid emitter markdown injection corrupts committed generated docs (the flagship "living documentation" artifact). |

Low-priority tail, fix if touching the area: #466 (trait doc XML escaping).

## Workstream 3 — Enforcement holes (T2, analysis)

The language's differentiators are its *enforced* obligations. Each hole below is a
way the enforcement story is silently untrue — several fire (or fail to fire) on the
repo's own `examples/`.

| Issue | Why it blocks |
|---|---|
| #496 | ContractValidator is blind to function-level `check … rejects` — false TRULIC3003 **on `examples/Core.trulic`**, closed-set escape. |
| #494 | Transition arrows to payload-carrying variants invisible to the transition graph — forbidden-path enforcement silently skipped; false TRULIC2021 **ships in `examples/`**. |
| #497 | TaintAnalyzer never walks lambda bodies — `@PII` flows untagged through `.map`/`.filter`. |
| #467 | Match pattern bindings launder `@PII` taint. |
| #468 | Rejection call-graph holes (by-name granularity, alias-qualified calls invisible). |
| #469 | Import resolution is file-enumeration-order dependent — same project, different results by OS. |
| #461 | Parser silently deletes a statement on a parse error inside an `if` block — recovered "success" with altered semantics. |
| #506 | Live verification never seeds workspace modules (`Initialize` is called only from tests) — cross-module results wrong until every file is manually opened. Cheap fix: call it from `OnInitialize` with the already-loaded workspace modules. |

| #391 | Undefined function/value references pass semantic analysis entirely and only fail in generated C# (`TRULIC2002` exists but is emitted solely by the `move` refactor) — same family as #463, promoted to blocking: a typo'd name is the first error every newcomer makes. |

Medium tail, strongly recommended: #498 (analysis reach holes: tables in match arms,
projection handlers), #470 (union inference guesses smallest superset → false
non-exhaustive), #512 + #483 (parser correctness/DX rounds).

## Workstream 4 — First 30 minutes (T4)

| Issue | Why it blocks |
|---|---|
| #342 | `trulic init` scaffolds almost nothing — no csproj, tool manifest, or generator reference, and its "Next steps" reference the removed `compile run`. This *is* the getting-started path, and a pinned-tool scaffold is also the prerequisite for any future default-on build gate (#294). |
| #479 | `trulic.json` handling broken across CLI and LSP: config errors exit 0 (inconsistently — `format`/`fix` hard-fail), relative `--input` discovery fails, LSP never reloads config, schema rejects the repo's own config. |
| #508 | getting-started / architecture / CONTEXT still document the xUnit surface that 0.2.0 removed — the tutorial doesn't work as written. |
| #505 | LSP `move` / Extract Type **corrupt files** three ways (dangling target import, imports inserted before `namespace` → unparseable file, multi-line `check` mangled with silent `because` loss). All empirically confirmed with fix sites identified — fix, or gate the refactors off for launch; shipping data loss is worse than shipping fewer refactors. |
| #484 | Extension activation fails with a raw error when the CLI isn't on PATH — likely the first thing a Marketplace installer sees. |
| #481 | CLI exit codes: unknown `--logger` exits 0, `proof status` skips unparseable files — CI recipes in docs must be trustworthy. |
| #507 | LSP surface gaps (dead go-to-definition on module names, completion suggesting nonexistent constructs). |

## Workstream 5 — Docs tell the truth (T3)

Strategy: **cut or mark, don't implement.** For every feature documented as shipped but
unimplemented, remove it from the spec or move it to an explicit "planned" appendix.
Implementing is optional; lying is not. Mostly editorial work, parallelizable.

- #476 — spec documents unimplemented `foreach`, map literals, tuple destructuring,
  §3.9.8 intrinsics, §3.12 LINQ API as shipped. Note severity: the *flagship §6.1
  verify example* uses map literals that don't parse, and several documented forms
  pass `compile check` then fail codegen. Adopt the issue's suggested permanent fix:
  **a CI job that extracts every fenced `.trulic` block from the docs and runs
  `compile check` on it** — this prevents the entire T3 class from recurring and is a
  go/no-go item below.
- #477 — physical units documented as shipped; actually a no-op with dead diagnostic
  codes. Remove from spec; park implementation with #368.
- #387 — pipe `|>`, operator lifting, implicit input binding advertised but stubs.
- #478, #513, #509 — spec self-contradictions, false layout rules, ADR/CHANGELOG claims
  vs implementation.
- #510 — stale top-level docs; **SECURITY.md must state the real supported line before
  the repo is public.**
- #388 — `Money` defined three incompatible ways across reference, examples, stdlib.
- #411, #410 — built-in error types and `proof`/`conjecture` missing from onboarding docs.
- #366, #376, #385 — philosophy/spec contradictions (indexing, operator semantics,
  capability casing).
- #504, #408 — shipped constructs (transition `verify`, shape-level tags, `implement`
  blocks) invisible in generated docs and the doc-artifact schema — the living-docs
  demo undersells itself.
- #406 — doc emitters render `@PII`/`@Secret` sample values unredacted; the governance
  promise must hold in the flagship artifact. Launch-minimum scope per the issue:
  redact `@Secret` (and `blocks [...]`-bearing tags) with a doc-emitter test; the
  `@PII` policy (mask vs author-chosen fakes + lint) can be decided without blocking.
- Division semantics honesty: the reference's division matrix implies `/` rejects with
  `DivisionError`, but codegen emits a raw divide and `DivideByZeroException` escapes
  (#355). The full fix needs the numeric type/effect-inference layer (large,
  post-launch — see non-blockers); for launch, fix the *docs* to state the actual 0.x
  semantics (div-by-zero is a defect, `DivisionError` reserved) so T3 holds.

## Workstream 6 — Runtime & stdlib safety

| Issue | Why it blocks |
|---|---|
| #472 | `ParseResult.Failure(empty)` becomes a null success; `ValidationResult.Error()` an error with no errors — boundary-parser trust. |
| #474 | `DomainOutcome` record equality is broken; `ToUtf8`/`FromUtf8` not a round-trip for unpaired surrogates. |
| #511 | A legally stored null in `TrulicMap` makes `Get` throw — write succeeds, read always crashes; `Option.Map` shares the null trap. Enforce no-null at every write entry point. |
| #431 | `TrulicMap` iteration/`ToString` order is per-process nondeterministic (randomized string hashing) — already reaches verify traces and generated docs, and becomes a silent determinism break the day any map-iteration intrinsic ships. Cheap fix (sorted backing store); do it before public ABI exposure. |
| #436 | stdlib `Security`: PBKDF2 accepts empty salt / `iterations: 1` silently. Launch scope per the issue: add `check` floors (salt ≥ 8, documented iteration minimum) — small; the MD5/SHA1 misuse-prevention *policy* can be decided post-launch. |

Should-fix or de-scope by marking the module experimental: #434/#395 (Money gaps),
#435 (Base64 error reporting), #393 (List/Map `.get` asymmetry), #475 (runtime DX, low).

## Workstream 7 — Contracts, mechanics, launch collateral

**Finish v0.3 first** (per #312): #210, #290, #311, #293, #294, #198 remain open
(#234 has landed per the changelog; sync the checklist).

**Contract pinning before external consumers exist:**
- #293 — pin the `VerificationResult` schema in `docs/spec/` (explicitly flagged
  "before v1.0"; do it before *anyone external* writes a consumer).
- #294 — build-time verification gating. Its own acceptance is "a decision is
  recorded", and the costs it documents (Z3 native binaries in every adopter build,
  SDK-floor rise, MSBuild incremental complexity) argue against implementing for
  launch. Launch scope: record the ADR (opt-in target later / never), and make the
  "build fails" promise true via the documented CI story — #342's scaffold and the
  getting-started guide wire `compile verify` into CI by default.

**Decisions to lock before launch** (cheap to decide now, expensive after adoption;
deciding ≠ fully implementing beyond the soundness fixes):
- #457 — integer model: lean recorded on the issue (keep ℤ + overflow-freedom
  refusal); ratify and amend ADR-0008. Blocks W1 anyway.
- #493 — module identity: **refined decision** (see the 2026-07-14 issue comment).
  Identity stays the full dotted module name (Option A core), but the `namespace`
  clause is **removed from the language** — the emit namespace lives only in
  `trulic.json`. The removal is a breaking language change and belongs before launch
  (it also moots #400 and #505's insert-before-`namespace` corruption mode). The
  companion opt-in folder-derived module-name prefixes (`trulic.json` setting; folder
  path supplies the prefix, file declares the leaf) is additive and non-breaking —
  strongly desirable for launch ergonomics but can ship right after if the window
  demands; its move-file-equals-rename semantics must be settled together with the
  #505 LSP rework either way. ADR records both plus the vendor-prefix convention for
  the future package ecosystem (#66).
- #384 — positional vs named variant construction (same variant currently accepts
  both; positional silently reintroduces the argument-order bug class).
- #382/#383 — verify-row grammar: the subject-less `(args)` row (copy-paste retarget
  hazard, `(n)` 1-tuple vs grouping ambiguity) and the mixed colon/colon-less `is { }`
  assertion grammar. Touches every verify block ever written — the single most
  user-visible grammar decision; decide and document even if lints come later.
- #355 — division by zero: reclassified after deep-read. The full reject-with-
  `DivisionError` fix requires per-expression type/effect inference the analyzer
  doesn't have — too large for the launch window. Decide the 0.x stance (defect,
  documented; `DivisionError` reserved) and align the docs (W5); implementation pairs
  with the numeric-inference layer post-launch.

**Publication mechanics (no code, do early, mostly parallel):**
1. Reserve names now: NuGet.org account + `Trulic.*` ID prefix reservation; VS Code
   Marketplace publisher ID. Squatting is irreversible embarrassment.
2. Create `NUGET_API_KEY` and `VSCE_PAT` secrets (publish.yml already handles both and
   skips gracefully when absent).
3. Package metadata polish: `PackageReadmeFile`, `PackageIcon` (PNG from logo.svg),
   `PackageTags`, extension Marketplace listing (icon, categories, screenshots/GIF of
   live verification — it's the wow moment).
4. Repo-public hygiene: full-history secret scan; review Actions permissions and
   branch protection for a public repo (fork PR secrets exposure); confirm
   LICENSE/CoC/CONTRIBUTING/issue templates (all present); update SECURITY.md (#510);
   enable Discussions (or point the question template somewhere real).
5. Label `good first issue` on a handful of curated items.

**Launch collateral:**
- #273 — the sample app (subscription billing on ASP.NET Core + EF/Postgres, outbox,
  hosted-service triggers, CI with verify + docs-drift gates) is the single
  highest-leverage credibility artifact and the announcement's centerpiece — the issue
  itself calls the missing end-to-end sample "the single biggest practical adoption
  blocker." Deep-read caveats: it's planned as a **separate repo**
  (`trulic/sample-subscription-billing`), it's the largest single work item in this
  plan, and the issue body predates ADR-0002 (verify-as-`[Fact]`s) and assumes the
  #269/#270 boundary-parser contract — re-scope it against the current toolchain
  before starting. It will also flush residual W2/W3 bugs, so schedule it *after* the
  correctness sweep with slack. If the timeline demands, a trimmed cut (no Postgres/
  outbox; in-memory host, same domain) still delivers most of the credibility; decide
  at Phase 3 entry. Also unblocks #302's corpus.
- Positioning: lead with "the verification layer for AI-written business logic" —
  machine-checkable obligations that agent-generated code can't drift past — alongside
  the classic DDD/living-documentation story.
- #165 (docs site) is nice-to-have; good generated Markdown on GitHub is enough for v1
  of the launch.
- README mutation badges showing red-vs-target is fine to ship — it reads as rigor,
  not weakness. #440 (formatter test debt) rides along normally.

---

## Explicit non-blockers

- All 23 `deferred` issues (#20, #22, #24, #28, #69, #77–#85, #124, #202, #204–#206,
  #213, #221, #232, #265, #279) — post-launch by definition; #232/#279 are `post-1.0`.
- Large `needs-decision` features: #353 (enum), #368 (units — docs cut via #477),
  #309 (stdlib hashing/dep policy), #66 (package manager), #346, #338, #339, #341,
  #352, #250, #165.
- Ergonomics/spec-completion that the preview banner honestly covers: #365, #367,
  #369, #370, #373–#379, #386, #394, #396–#401, #403, #417, #418, #428, #425,
  #302, #337, #362, #440. Triage individually post-launch.
- #355 implementation (fallible `/` with `Result`-threading) — pairs with the
  numeric type/effect-inference layer; only the docs-honesty half (W5) and the 0.x
  stance decision block launch.

## PR grouping

The launch-blocker set collapses into ~19 PRs when grouped by shared fix surface and
shared test harness (the repo convention favors larger PRs over fragmented
follow-ups). Groups are sized so one reviewer context covers the whole diff; issues
in one group touch the same files or the same golden/test infrastructure. All
decision gates below are resolved (ADR-0009…0017), so every group is startable;
where a group executes an ADR, the ADR is the spec.

**Verification (W1)**
1. **Constraint-complete SMT encoding** — #499 + #458 + #500. All three are "the
   encoder omits constraints it already knows" (function `check`s, refined-alias
   checks, projection domain axioms); same files (`SmtEncoder`, `SmtExprEncoder`,
   `ModuleVcGenerator`), same test harness, and the fixes compound (a precondition
   assumed via #499 may reference an alias needing #458).
2. **Verdict honesty** — #457 + #459, per ADR-0009/0010. Defect-freedom
   side-conditions (overflow **and** divisor-nonzero **and** index-in-bounds)
   discharged via the refusal predicate; sampler widened to full width with
   defect witnesses → `Failed`; witness-first rejection-completeness with the
   driver ordering (rows before module VCs); `DivisionError` removed from the
   built-in surface (ADR-0009 cancels #355).
3. **Verification runtime hygiene** — #482 + #425 + #426 + #427. Failure-output DX,
   claim-level cancellation, driver filtering, cache pruning; all
   `Trulic.Verification` internals with the scheduler/driver test seam.

**Codegen (W2)**
4. **Emitter correctness sweep** — #465 + #502 + #359 + #471(codegen half) + #452
   per ADR-0011 (capabilities become required non-nullable parameters, injected
   defaults and the Logic Hash's capability-defaults input deleted) + the `Seed`
   withdrawal (ADR-0017: `Seed` leaves the capability set; `using [Seed]` becomes
   an unknown-capability diagnostic). All `CodeGen/*Emitter` fixes for valid-input
   miscompiles, pinned by `CodeGenCompilationTests` + golden snapshots regenerated
   once for the whole PR.
5. **DomainOutcome-aware verify/facade emission** — #501. A coherent subsystem
   rework, its own PR.
6. **Doc-emitter correctness + schema completeness** — #503 + #466 + #504 + #408 +
   #406 + #418. Escaping, missing constructs, `@Secret` redaction — both emitters +
   `doc-artifact.schema.json` move together (per repo convention), one golden refresh.

**Analysis (W3)**
7. **Analyzer catches what codegen would break** — #463 + #391 + #470 + #498.
   Semantic-analysis gaps whose symptom is a Roslyn error or false diagnostic;
   shared negative-test pattern in the analyzer test classes.
8. **Contract & rejection enforcement** — #496 + #468. ContractValidator +
   rejection call-graph, one subsystem.
9. **Taint completeness** — #497 + #467. Lambda bodies + match bindings, same
   analyzer, same `@PII` test fixtures.
10. **Transition-graph integrity** — #494 + #495. The analysis hole and the parser
    ambiguity that both let transitions escape the graph; fixes verified by the same
    examples-corpus assertions.
11. **Parser correctness sweep** — #461 + #512 + #483. Recovery, mis-parses, DX;
    `NegativeParserTests` + message-snapshot goldens in one refresh.
12. **Module resolution & identity** — #469 + #493 per ADR-0014. Deterministic
    import resolution; `namespace` clause removal (parser, AST, formatter, docs,
    VS Code grammar); the `module_names { mode, root, prefix }` config with
    verbatim segments, `-`→`_` mapping, portable case/separator collision
    refusal, outside-root hard error; the moved-module import hint. The LSP
    file-move-as-rename lands with PR 14's refactor rework. One story: "how a
    module gets its name and finds its imports."

**Tooling (W4)**
13. **CLI first-run correctness** — #342 + #479(CLI half) + #481. init scaffolding
    (csproj + tool manifest + the CI verify gate per ADR-0016 + `--pattern`
    support per ADR-0015), config loading/exit codes, logger validation; one
    Spectre command-surface diff. The #294 ADR itself is already written
    (ADR-0016) — this PR implements the scaffold half.
14. **LSP correctness** — #505 + #428 + #506 + #507 + #484 + #479(LSP half).
    Refactor corruption, workspace seeding, config reload, activation UX; all
    `Trulic.Lsp` against the in-memory-workspace test harness. If it reviews too
    large, split refactors (#505+#428) from server lifecycle (rest).

**Docs (W5)** — editorial, parallel to everything
15. **Language-reference truthfulness** — #476 + #477 + #387 + #478 + #513 + #366 +
    #376 + #385 + the docs-snippets CI gate, executing ADR-0017's dispositions:
    the "Planned constructs" appendix, the recorded rejections, constrained-alias
    rewrites of the units examples, the boundary-supplied map story, the §3.10
    intrinsic table generated from `IntrinsicMemberCalls`, the ADR-0009 defect
    semantics (division matrix, §5.5), and the ADR-0012/0013 grammar documentation.
    Sequencing: the §4.6 facade-contract rewrite is the one section that waits for
    PR 5; everything else is parallel.
16. **Onboarding & top-level docs refresh** — #508 + #510 + #509 + #411 + #410 +
    #388. getting-started rewrite against the real CLI, SECURITY.md, ADR/CHANGELOG
    claims, Money reconciliation.

**Runtime & stdlib (W6)**
17. **Runtime correctness & determinism** — #472 + #474 + #511 + #431 +
    #471(runtime half) + #393/#435/#475 where cheap. One project
    (`Trulic.Runtime`), one test suite, one ABI-review pass.
18. **stdlib contraction + Money template** — per ADR-0015: #436 PBKDF2 floors
    (Security stays stdlib); `Standard.Money` extracted to the first
    domain-pattern template — reconciled definition (#388), signed with
    `NegativeAmount` deleted, guarded comparisons (#434), `Allocate` with its
    sums-to-the-whole proof (#395), `.public.txt` pin retired, decision-point
    comments in the template. `init --pattern` plumbing rides in PR 13.

**New — from the Session B ADRs:**

19. **Verify-surface grammar implementation** — ADR-0012 + ADR-0013: the `it`
    subject keyword with row-leading-tuple sugar (parser + analyzer + verification
    runtime + LSP resolution + VS Code grammar), the widened `is { }` expectation
    slot with predicate chains, the arity-based construction/pattern rule with
    diagnostic + quick-fix, `compile fix` migrations (colon-less field comparisons,
    positional→named), and the examples-corpus sweep (including the corrected
    commutativity proof). Spans parser through LSP but is one coherent language
    change; the formatter and both doc emitters pick up the new forms in the same
    PR.

Standalone: #293 (schema pin — small, mechanical, early; carries ADR-0010's
discharge-reason field). #273 (sample app) is its own repo and now *adopts the
Money template via `init --pattern`* as its opening move. Suggested review
discipline for the bigger groups: one commit per issue inside the PR, so the diff
reads issue-by-issue even when the PR is large.

### Decision gate

Most groups can start immediately — their issues specify the fix. Five are gated on
decisions, which cluster into four sessions (each ends in an ADR or a spec section,
so run them grill-with-docs style and capture the outcome inline):

- **Session A — verification semantics: RESOLVED 2026-07-15** (ADR-0009/0010/0011).
  Defects (overflow, div-by-zero, indexing) are a closed thrown category; `Verified`
  claims defect-freedom via side-conditions, refusing what it can't discharge; the
  sampler samples full width and fails on defect witnesses. #355 is **cancelled**
  (docs correction only). #459 discharges witness-first → symbolic → Refused, with
  UNSAT promoted to `Failed` (dead-contract-member enforcement). #452: capabilities
  are required non-nullable host parameters, no generated defaults or convenience
  overloads; Logic Hash drops capability defaults. PRs 2 and the #452 slice of PR 4
  are now ungated; PR 2's scope follows ADR-0009 §Decision, and the #459 fix (PR 2)
  gains the driver ordering noted in ADR-0010.
- **Session B — verify surface grammar: RESOLVED 2026-07-15** (ADR-0012/0013).
  #382: subject keyword `it` with the row-leading tuple as sugar for `it(args)` —
  non-breaking, removes the one-application ceiling (real commutativity/idempotence
  proofs become writable), unifies transitions/projections. #383: colon is the single
  `is { }` field binder with a wide expectation slot (value, predicate, predicate
  chain, nested block); bare boolean expressions only for whole-subject predicates.
  #384: named-record construction and patterns required at ≥2 payload fields,
  positional at 0–1; `compile fix` migrations. The spec half of PR 15 is ungated;
  parser/analyzer work for `it`, expectation chains, and the arity rule joins the
  relevant W2/W3 PR groups.
- **Session C — module identity & layout: RESOLVED 2026-07-15** (ADR-0014).
  Identity = full dotted name; `namespace` clause removed (config-only emit
  namespace); folder derivation via `module_names { mode, root, prefix }` with
  compositional FQNs, convention-free verbatim segments (`-`→`_` only, emitters own
  casing), portable case/separator collision refusal, filename advisory-only,
  hard error outside root, move = rename (LSP file-move → rename refactor; targeted
  moved-module hint on stale imports, in launch scope). PR 12 is ungated.
- **Session D — docs & emission policy: RESOLVED 2026-07-15** (ADR-0015/0016/0017).
  #406: `@Secret` always redacted, `@PII` rendered (stance documented; knob additive
  later). #476/#477/#387: per-feature dispositions in ADR-0017 — cut-by-default to a
  "Planned constructs" appendix; dual LINQ naming, ambient operator lifting, and
  §3.9.8 constructor intrinsics **rejected** outright; the `Seed` capability
  **withdrawn** until #369's design; §4.6 rewritten as the real facade contract
  after PR 5. #294: ADR-0016 — LSP + CI are the channels, `dotnet build` never
  verifies by default (permanent), opt-in target demand-gated; #294 closes.
  Money: ADR-0015 — stdlib contracts to extern-only; Money becomes the first
  **domain-pattern template** (reconciled, signed, guarded comparisons, `Allocate`
  with proof; no scalar divide), retiring its `.public.txt` pin; #388/#434/#395
  resolve accordingly and PR 18 becomes "Security floors + Money template
  extraction". PR 6 is ungated. **All four sessions are resolved — every PR group
  is now ungated.**

Everything not listed here is ungated: PRs 1 (SMT encoding), 3, 4 (minus the #452
slice), 5, 7–11, 13–14, 17–18 and the #293 pin can start in parallel with the
sessions.

## Sequencing

**Phase 0 — now, parallel with everything:** publication mechanics 1–5, decision batch,
sync #312 checklist.

**Phase 1 — close v0.3:** #210, #290, #311, #293, #294, #198. Tag v0.3.0 (internal,
same pipeline — a full dress rehearsal of release.yml → publish.yml with real secrets
against NuGet/Marketplace is itself a Phase 1 exit criterion; 0.x versions are
unlistable/deprecatable on NuGet if desired).

**Phase 2 — v0.4 milestone, the launch-blocker set (~45 issues):** W1 soundness first
(it gates what the sample app can claim), W2/W3 correctness sweep, W4 first-contact,
W5 docs truth, W6 stdlib safety. W5 is editorial and fully parallelizable.

**Phase 3 — launch candidate:** build #273 sample app on the fixed toolchain (it will
flush residual W2/W3 bugs — schedule slack for that); clean-machine dry run of
getting-started by someone who didn't write it; cut `v0.4.0`; publish; flip repo
public; announce.

## Go / no-go checklist

- [ ] Zero open `soundness`-labeled issues; W1 closed.
- [ ] `examples/` + `stdlib/` + sample app: compile, verify, and emitted C# compiles
      with zero diagnostics — enforced in CI (largely exists; extend to the sample app).
- [ ] No false diagnostics on `examples/` (#496, #494 gone).
- [ ] Getting-started dry run passes on a clean machine via public artifacts only.
- [ ] LSP refactors either fixed (#505) or disabled; no known data-loss paths.
- [ ] Spec contains no feature that doesn't exist (#476, #477, #387 resolved by cut or mark).
- [ ] Docs-snippets CI gate: every fenced `.trulic` block in `docs/` passes `compile check`.
- [ ] Runtime determinism: `TrulicMap` iteration/`ToString` stable across processes (#431); no injected capability defaults (#452).
- [ ] SECURITY.md, README banner, CHANGELOG current; #312 checklist synced.
- [ ] NuGet prefix + Marketplace publisher reserved; secrets in place; dress-rehearsal
      publish completed.
- [ ] Announcement post + sample-app README reviewed.
