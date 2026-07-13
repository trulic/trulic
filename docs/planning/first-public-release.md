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
| #457 | SMT / sampler / runtime disagree on the integer model (unbounded ℤ vs BigInteger vs checked `long`). Needs a decision (ADR-0008 territory), then alignment. |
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
| #506 | Live verification never seeds workspace modules — cross-module results wrong until every file is manually opened. |

Medium tail, strongly recommended: #498 (analysis reach holes: tables in match arms,
projection handlers), #470 (union inference guesses smallest superset → false
non-exhaustive), #512 + #483 (parser correctness/DX rounds), #391 (undefined
references only fail in generated C# — same family as #463).

## Workstream 4 — First 30 minutes (T4)

| Issue | Why it blocks |
|---|---|
| #342 | `trulic init` scaffolds almost nothing — no csproj, tool manifest, or generator reference. This *is* the getting-started path. |
| #479 | `trulic.json` handling broken across CLI and LSP: config errors exit 0, relative `--input` discovery fails, schema rejects its own config. |
| #508 | getting-started / architecture / CONTEXT still document the xUnit surface that 0.2.0 removed — the tutorial doesn't work as written. |
| #505 | LSP `move` / Extract Type **corrupt files** (dangling imports, dropped `because` clauses). Fix, or gate the refactors off for launch — shipping data loss is worse than shipping fewer refactors. |
| #484 | Extension activation fails with a raw error when the CLI isn't on PATH — likely the first thing a Marketplace installer sees. |
| #481 | CLI exit codes: unknown `--logger` exits 0, `proof status` skips unparseable files — CI recipes in docs must be trustworthy. |
| #507 | LSP surface gaps (dead go-to-definition on module names, completion suggesting nonexistent constructs). |

## Workstream 5 — Docs tell the truth (T3)

Strategy: **cut or mark, don't implement.** For every feature documented as shipped but
unimplemented, remove it from the spec or move it to an explicit "planned" appendix.
Implementing is optional; lying is not. Mostly editorial work, parallelizable.

- #476 — spec documents unimplemented `foreach`, map literals, tuple destructuring,
  §3.9.8 intrinsics, §3.12 LINQ API as shipped.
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
  promise must hold in the flagship artifact (decide + implement redaction or a loud
  opt-in).

## Workstream 6 — Runtime & stdlib safety

| Issue | Why it blocks |
|---|---|
| #472 | `ParseResult.Failure(empty)` becomes a null success; `ValidationResult.Error()` an error with no errors — boundary-parser trust. |
| #474 | `DomainOutcome` record equality is broken; `ToUtf8`/`FromUtf8` not a round-trip for unpaired surrogates. |
| #511 | A legally stored value in `TrulicMap` can never be read back (`Get` throws). |
| #431 | `TrulicMap` iteration order is per-process nondeterministic — a determinism landmine in a language that promises determinism. |
| #436 | stdlib `Security`: PBKDF2 with no salt/iteration floor. A correctness-branded language cannot ship an unsafe-by-default crypto surface — fix floors, or cut/mark the module experimental. |

Should-fix or de-scope by marking the module experimental: #434/#395 (Money gaps),
#435 (Base64 error reporting), #393 (List/Map `.get` asymmetry), #475 (runtime DX, low).

## Workstream 7 — Contracts, mechanics, launch collateral

**Finish v0.3 first** (per #312): #210, #290, #311, #293, #294, #198 remain open
(#234 has landed per the changelog; sync the checklist).

**Contract pinning before external consumers exist:**
- #293 — pin the `VerificationResult` schema in `docs/spec/` (explicitly flagged
  "before v1.0"; do it before *anyone external* writes a consumer).
- #294 — MSBuild target for build-time verification gating. The design philosophy says
  "the build fails"; today that's only true if you wire the CLI yourself. This makes
  the core promise real for `dotnet build` users — strongly recommended for launch.

**Decisions to lock before launch** (cheap to decide now, expensive after adoption;
deciding ≠ fully implementing beyond the soundness fixes):
- #457 — the integer model (blocks W1 anyway).
- #493 — module identity: name vs FQN.
- #355 — division by zero: reject with `DivisionError` vs defect.
- #384 — positional vs named variant construction (or keep both, documented).
- #382/#383 — verify-row grammar (touches every verify block ever written).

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
- #273 — the sample app (Trulic + ASP.NET Core + Postgres subscription billing) is the
  single highest-leverage credibility artifact: it proves the functional-core /
  imperative-shell story end-to-end and becomes the announcement's centerpiece.
  Strongly recommended for launch; also unblocks #302's corpus.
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
  #369, #370, #373–#379, #386, #394, #396–#401, #403, #417, #418, #428, #425, #452,
  #302, #337, #362, #440. Triage individually post-launch.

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
- [ ] SECURITY.md, README banner, CHANGELOG current; #312 checklist synced.
- [ ] NuGet prefix + Marketplace publisher reserved; secrets in place; dress-rehearsal
      publish completed.
- [ ] Announcement post + sample-app README reviewed.
