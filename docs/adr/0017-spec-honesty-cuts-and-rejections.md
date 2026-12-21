---
status: accepted
date: 2026-07-15
amended: 2026-12-18
---

# The language reference describes what ships

Examples in the reference once passed analysis but failed code generation.
A separate appendix also listed constructs after they shipped. Both problems
made it hard to tell which examples an author could run.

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
- Keep proposals in the issue tracker. The reference describes supported
  constructs and their limits. Reserve a word only when the parser uses it.

## Decisions

- Collection operations cover iteration. `foreach`, `in`, `and`, `or` and
  `exists` remain ordinary identifiers.
- [ADR-0027](0027-map-construction-without-entries.md) records how a rule
  constructs a map.
- A constrained alias such as `type WeightKg: Decimal check value > 0.0`
  gives a quantity a domain type and states its validity rule.

**Rejected alternatives**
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
  generated.
- **Constructor intrinsics** (`Option.some`, `Result.ok`). Method-style
  constructors would duplicate `Some(x)`, `None` and list literals.
  `Result.ok/error` also conflicts with TRULIC2044.

**Withdrawn:**
- **The `Seed` capability.** Its only documented consumption API
  (`Seed.nextInteger()` via tuple destructuring) never existed; `Moment` and
  `CauseId` are plain values, but a seed is only useful through an API — and
  ADR-0011 would force hosts to supply a value nothing can read.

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
