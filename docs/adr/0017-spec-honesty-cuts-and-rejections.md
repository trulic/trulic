---
status: accepted
date: 2026-07-15
amended: 2026-12-18
---

# Spec honesty: cut-by-default, the Planned appendix, and deliberate rejections

> **Amendment 2026-09-02.** The "Planned constructs" appendix is removed. It was
> the one surface for futures with no gate behind it: its `fold` example did
> not parse for three weeks after #732 reported it, the body's §3.9 still
> called map construction planned after ADR-0027 shipped it, and the tracker
> held around thirty deferred language constructs the appendix never listed
> while four of its six entries had no issue at all. Futures now live in the
> issue tracker, one issue per construct under the `deferred` label. The
> reference documents the shipping language and does not mention a deferred
> construct, not even to say it is absent: an absence sentence goes stale the
> day the construct lands, which is how the appendix drifted. The
> dispositions below keep their issue numbers so nothing
> the appendix held is lost: `foreach` #917, `Map.entries` #918, tuple
> destructuring #919, `List.range` #920, the aggregates #750, physical units
> #368, the pipe #921. ADR-0027's references to §A.2 and §A.3 name entries of
> the removed appendix and now resolve to #918 and #919.

The language reference documented multiple constructs as shipped that do not
exist (#476, #477, #387) — several fail codegen after passing analysis,
and the flagship examples were built on two of them. This ADR records the
per-feature dispositions so they are not re-litigated ad hoc, and the standing
policy for futures.

## Policy

- **Nothing is documented as shipped unless it is implemented**, enforced
  mechanically: a CI gate extracts every fenced `.trulic` block in `docs/`
  and runs analysis. A block that is a complete, copy-pasteable module
  opts in to the stronger contract with an `emit` flag on its fence info
  string: its emitted C# must also compile. Analysis
  alone cannot see a codegen defect, so a documented example can pass analysis
  and still not build (#586).
- **A rule the build enforces is DEMONSTRATED, not asserted.** A block showing
  the refused program carries a `fails <CODE>` flag, and the gate insists that
  code is still raised on it. Prose asserting a refusal is re-read by nobody
  and an `ignore`d counter-example is compiled by nobody, so both go on
  describing a rule the toolchain may have stopped applying — which is how the
  Contract Rejection Obligation claim stood in four documents for four
  releases while `TRULIC3002` shipped as a warning (#859).
- **A row in a doc is EXECUTED, not merely compiled.** The `emit` block's rows
  run through `trulic compile` and the gate fails on a row that does not hold
  (#866) — `verify`, `proof` and `conjecture` alike. Compilation cannot reach a
  row's verdict — a row asserts a value — so without this the language's own
  verification vocabulary sat in the reference manual unable to report a
  failure, which is the shape #864 names. The gate reaches `emit` blocks ONLY:
  the documented rows outside them are not executed, and how many there are, is
  asserted by
  `DocsSnippetsCompilationTests.RowsOutsideTheExecutedSet_AreCountedNotHidden`
  rather than restated here. An `emit` block whose rows cannot run says so with
  a `no-verify` flag and is enumerated in the gate, because an opt-out inferred
  from absence is the same silent skip in a different place; carrying no rows
  is not a reason to take it, since a block can always be given rows.
- Futures live in exactly one place: the **issue tracker**, one issue per
  construct under the `deferred` label (amended 2026-09-02; the original
  policy was a "Planned constructs" appendix in the reference). The reference
  documents what ships and says nothing about a deferred construct; a reader
  who wants the futures reads the tracker. A word is reserved only when the
  parser consumes it (#917), pinned by a test over `Token.Keywords`.

## Dispositions

**Deferred (formerly the appendix; each now a tracked issue):**
- `foreach` / `exists` — decided in #917 (2026-10-22): no loop statement
  joins the language, and `foreach`, `in`, `and`, `or`, and `exists` are
  released as ordinary identifiers (aggregates, `fold`, and `filter(...).head()`
  / `any` cover the three loop jobs; a word is reserved only when the parser
  consumes it).
- Map literals and in-source map construction — maps are **boundary-supplied**
  for now (host constructs; domain reads/transforms via the real intrinsic
  set). One post-launch "map story" issue covers literals + constructors +
  `keys`/`values`/`entries` coherently (landed by ADR-0027 except `entries`, #918).
- Tuple destructuring in `let` (#919).
- `List.range` — `fold` is the idiom meanwhile (#920). The convenience
  aggregates `sum`, `count`, `min` and `max` were deferred here too; #750
  shipped them as §3.12 members.
- Physical units (§3.2) — design parked with #368; the dead codes
  TRULIC2017/2018 are deleted. Examples rewrite to **constrained aliases**
  (`type WeightKg: Decimal check value > 0.0`), which is the language's own
  answer to domain-typed quantities and what units would desugar to anyway.
- Pipe `|>` — returns only together with its lifting semantics, designed as
  one piece (#921).

**Rejected (recorded so they are not proposed again):**
- **`average`** as a fifth aggregate (#750): a mean over `Integer` keys is
  not an `Integer` (§4.8.4), an empty sequence makes the divisor zero
  (§4.8.3), and an intrinsic would have to settle both silently. It is
  written as a `sum` divided by a `count`, where the author states the
  divisor guard and, where the result narrows, the rounding (§4.8.5).
- **Dual LINQ naming** (`.Select` alias of `map`, …): two spellings of one
  operation is designed-in inconsistency. One lowercase vocabulary; unknown
  member calls are analyzer errors with "did you mean" suggestions.
- **Ambient operator lifting** (§4.3): silent lifting makes `a + b`'s type and
  rejection behavior depend on invisible context, against the language's
  explicitness stance. Operators see plain values, and rejections propagate at
  call boundaries: a statement runs a rejecting operand in source order and
  returns its rejection (§4.3, [ADR-0072](0072-operands-run-once-in-source-order.md)).
  The decision against lifting does not rest on how that propagation is
  generated. Revisit only inside an explicit
  pipe design, where the lifting would have a visible marker.
- **§3.9.8 constructor intrinsics** (`Option.some`, `Result.ok`, …): deleted,
  not planned — `Some(x)`/`None` variant construction and list literals are
  the real forms and adding method-style twins would create the dual-naming
  problem above. `Result.ok/error` additionally contradicts TRULIC2044.

**Withdrawn:**
- **The `Seed` capability.** Its only documented consumption API
  (`Seed.nextInteger()` via tuple destructuring) never existed; `Moment` and
  `CauseId` are plain values, but a seed is only useful through an API — and
  ADR-0011 would force hosts to supply a value nothing can read. `Seed`
  returns with the #369 design (split/derive API for seeded draws —
  regulated lotteries, trial randomization — plus hash-based deterministic
  bucketing for the A/B-style cases that don't need randomness at all).

## Typed .NET calls (amendment 2026-12-18)

The decision to keep implicit input binding in §4.6 assumed that one call
could validate a primitive and still tell the host why a rule refused it.
In #1857 the generated facade reduced an alias rejection to text. A rule
with its own rejection then gave the caller `object` for either error.

The host now builds the input and calls the typed function. [ADR-0041](0041-a-landing-is-a-call-that-can-reject.md)
gives the host the alias rejection through `Create`. [ADR-0052](0052-alias-default-guards-input-wire-casing-and-json-alignment.md)
covers full and partial input. The rule keeps its [declared rejections](0069-a-function-check-declares-its-rejection.md).

This assumes that the host owns the response to invalid input. A generated
union per function would preserve both types but would also choose how
each application groups validation and domain errors. Instead, callers of
`FunctionsFacade` must migrate to [typed calls](../language-reference.md#46-typed-net-calls).
An application can name its own adapter and combine the errors there.

## Generated-docs emission policy (#406)

[ADR-0066](0066-tag-arguments-and-redaction.md) amends this policy. A tag
argument follows the same protection as a rule when it calls a helper.

- `@Secret` and any tag that declares `redacts`: sample values and verify
  literals are **always redacted** in both doc emitters, non-configurable,
  pinned by an emitter test. A function's rule (#1384) follows the same
  policy: a pattern matched against a hidden value, a cell that reads one,
  and the result of a hidden return are redacted, in every rule form, in
  every nested `match` and `table`, and in the collapsed source. A cell
  reads a hidden value when it reads a redacting parameter, a name a
  pattern binds at a declared field that carries a redacting tag, a tagged
  member, or a call whose return carries one. A value at a tagged field and
  an argument passed to a redacting parameter of the called function, as
  the binder resolves the call, read as the placeholder, in a rule, verify
  row, and caller quote. The declared parameter supplies protection even
  when the caller does not import its type. A receiver fills the first parameter; named verify
  inputs fill their declared parameters. A return can depend on a protected
  argument even when the helper declares a different tag. The guide follows
  the same return paths as the contract check. This keeps a fixed public
  replacement visible. The guide hides protected fields of rejection payloads
  in checks as it does in rows. A transition protects command arguments,
  checks and guards by the same rule. A field keeps its protection in
  `init` and `with`. The guide applies these rules before it builds
  search entries, caller quotes, mutation evidence and failure reports.
  A renderer cannot recover the source of a value from text alone.
  The XML comments on generated C# carry no sample
  value and no verify row (#922), so they hold nothing to redact.
- `@PII` without `redacts` stays visible. Example values are authored source; the
  governance docs state the stance — treat sample values as public
  documentation and never paste real data into them.

## Text that writes source again (amendment 2026-12-20)

In #1975 a failed build showed a protected value in the help of `TRULIC2067`,
and the guide hid the same value in the row. A passing build showed one in the
help of `TRULIC6006`, and a `TRULIC3017` survivor showed one in its suggested
row. Each of these texts wrote the row again, but did not read the decision that
hides the values of a row.

The help of `TRULIC2067` and `TRULIC6006` and the messages of `TRULIC2220` and
`TRULIC2221` write a row or a definition again. They now read that decision. Each
shows `[redacted]` for each value that the guide hides, and it keeps the case,
the field names, the labels and each public value. The build output, the reports,
the guide and the editor show the same text. A fix still writes the source as
the author wrote it. The guide binds a suggested row in a verify block of its
function, so it hides the values that the same written row hides.

We rejected two other designs:

- Drop the whole help when a row holds a protected value. The author then loses
  the case, the field names and the safe inputs.
- Match the value text in the help. A renderer cannot recover the source of a
  value from text alone.

The decision assumes that a diagnostic can read the bound modules of its build.
A diagnostic that the parser reports before the binder runs reads them after the
binding. Other messages that quote a row, such as `TRULIC2188`, do not read the
decision yet.
