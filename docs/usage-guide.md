# Usage Guide

> [Back to README](../README.md)

This guide walks through Trulic's features in the order you will typically use them when modeling a domain. Each section introduces a concept, shows practical syntax, and explains when to reach for it. For exhaustive syntax details, see the [Language Reference](language-reference.md). For a short answer in the terminal, run `trulic guide`.

## Table of Contents

- [Upgrade from 0.4 to 0.5](#upgrade-from-04-to-05)
- [1. Modules & Imports](#1-modules--imports)
- [2. Constrained Types](#2-constrained-types)
- [3. Unions](#3-unions)
- [4. Shapes](#4-shapes)
- [4a. Entities](#4a-entities)
- [5. Errors](#5-errors)
- [6. Pure Functions](#6-pure-functions)
- [7. Verification Blocks](#7-verification-blocks)
- [7a. Beyond `verify`: `verify … forall`](#7a-beyond-verify-verify--forall)
- [8. State Machines](#8-state-machines)
- [9. Decision Tables & Rounding](#9-decision-tables--rounding)
- [10. Contextual Functions & Capabilities](#10-contextual-functions--capabilities)
- [11. Domain Events & Projections](#11-domain-events--projections)
- [12. Traits](#12-traits)
- [13. Generic Types](#13-generic-types)
- [14. Tags & Governance](#14-tags--governance)
- [15. Boundary Patterns](#15-boundary-patterns)
  - [15.1 Preconditions for Cross-Aggregate Facts](#151-preconditions-for-cross-aggregate-facts)
  - [15.2 Time-Based Rules and Scheduled Triggers](#152-time-based-rules-and-scheduled-triggers)
  - [15.3 Accumulating Boundary Validation](#153-accumulating-boundary-validation)
  - [15.4 Governed Creation, Atomic Updates, and Restoration](#154-governed-creation-atomic-updates-and-restoration)
  - [15.5 Standalone Domain Library Layout](#155-standalone-domain-library-layout)
  - [15.6 Release a domain library as a package](#156-release-a-domain-library-as-a-package)
  - [15.7 Use examples in C# tests](#157-use-examples-in-c-tests)
  - [15.8 Check a host against its rules](#158-check-a-host-against-its-rules)
- [16. Authoring & Refactoring](#16-authoring--refactoring)

---

## 1. Modules & Imports

Every `.trulic` file declares a module. Modules namespace your types and functions and control visibility across files.

```trulic ignore
module Commerce.Orders

import Commerce.Shared
```

Import specific types to avoid namespace collisions:

```trulic ignore
import Commerce.Shared { Money, Email }
```

Or alias an entire module:

```trulic ignore
import Commerce.Shared as Shared
```

A `rationale` block provides business context for the module. Tooling extracts it into generated documentation.

```trulic
rationale {
  Order processing enforces a strict state machine to ensure
  payment is collected before fulfillment.
}
```

## 2. Constrained Types

Constrained types (aliases) wrap a primitive and enforce a domain invariant at construction. If a value of this type exists, it is guaranteed valid.

```trulic
type Email: String
  check value.contains("@") rejects InvalidEmail("Invalid email format")

type Money: Rational
  check value >= 0.0 rejects InvalidMoney("Money cannot be negative")

type Quantity: Integer
  check value > 0 rejects InvalidQuantity("Quantity must be positive")
```

- `value` refers to the input being validated
- `rejects` declares the error produced when the check fails
- Multiple checks can be stacked; validation is fail-fast (first failure stops)

Use constrained types to push validation to the boundary. Inside your domain, `Money` is always non-negative — no defensive checks needed.

## 3. Unions

Unions model a closed set of mutually exclusive alternatives. They are the primary tool for representing state, choices, and domain-specific enumerations.

```trulic
union OrderStatus {
  Draft
  Submitted
  Confirmed
  Paid
  Shipped
  Cancelled(Reason: String)
}
```

Variants can be simple labels or carry typed fields. Use `match` to handle all cases:

```trulic ignore
match order.Status {
  Draft     => // ...
  Submitted => // ...
  Confirmed => // ...
  Paid      => // ...
  Shipped   => // ...
  Cancelled => // ...
}
```

## 4. Shapes

Shapes are immutable domain records. They group related fields and can carry attached examples, invariant checks, and state machine transitions.

```trulic ignore
shape Order {
  Id: Uuid
  CustomerId: Uuid
  CustomerEmail: Email
  Status: OrderStatus
  Items: List<LineItem>
  Total: Money

  check Items.Length > 0 rejects OrderError.EmptyOrder
    because "An order must have at least one item"

  example Draft {
    Id: "11111111-1111-1111-1111-111111111111"
    CustomerId: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"
    CustomerEmail: "customer@example.com"
    Status: OrderStatus.Draft
    Items: [LineItem.Standard]
    Total: 20.00
  }
}
```

**Examples** serve double duty: they are documentation for readers and reusable test fixtures in verification blocks. Reference them as `Order.Draft` or `LineItem.Standard`.

**Immutable updates** use `with` to produce a new value with specific fields changed:

```trulic ignore
order with { Status: OrderStatus.Confirmed }
```

Deep path updates reach into nested structures:

```trulic ignore
order with { Flags.Priority: true }
```

## 4a. Entities

An `entity` is a shape with **identity**: two instances are equal when their identity fields match, regardless of other field values. Use `entity` for aggregates and consistency boundaries; use `shape` for value objects.

**Conventional identity** — the compiler infers the identity field automatically when it is named `Id` or `{EntityName}Id`:

```trulic ignore
entity Order {
  Id: Uuid            // Convention: "Id" → identity
  Status: OrderStatus
  Total: Money
}

entity User {
  UserId: Uuid        // Convention: "{EntityName}Id" → identity
  Email: Email
}
```

**Explicit identity** — use a parenthesized clause for non-conventional names or composite keys:

```trulic
type Email: String

// Non-conventional name
entity Customer(Email) {
  Email: Email
  Name: String
}

// Composite key
entity Enrollment(StudentId, CourseId) {
  StudentId: Uuid
  CourseId: Uuid
  Grade: Option<String>
}
```

Identity fields must be non-optional and not a collection type. All other syntax (traits, checks, transitions, examples) works exactly as with `shape`.

## 5. Errors

```trulic
type Money: Rational

error OrderError {
  InvalidStateTransition(From: String, To: String)
  InvalidPayment(Expected: Money, Received: Money)
  TooManyItems(Attempted: Integer, Max: Integer)
  EmptyOrder
}
```

Functions declare which errors they can produce with `rejects`, and use `reject` to return an error:

```trulic ignore
pure Submit(order: Order): Order rejects OrderError {
  match order.Status {
    Draft => return order with { Status: OrderStatus.Submitted }
    _     => reject OrderError.InvalidStateTransition("NonDraft", "Submitted")
  }
}
```

The compiler enforces a closed rejection set — a function cannot reject with an error it did not declare. A `check … rejects` on a function follows the same rule: the `rejects` clause must carry the rejection (TRULIC3004 otherwise). A caller handles the rejection with a `match` on the call, or declares it in its own clause. A lambda cannot declare a rejection, so it handles the call in place:

```trulic emit
module Guide.SafeDivide

error MathError {
  DivideByZero
}

/// Divides a by b.
pure SafeDiv(a: Integer, b: Integer): Rational
  rejects MathError
  check b != 0 rejects MathError.DivideByZero
{
  return a / b

  verify "divides" {
    (a: 10, b: 4) == 5/2
    (a: 10, b: 0) rejects MathError.DivideByZero
  }
}

/// Divides ten by each divisor; a zero divisor gives zero.
pure Scale(xs: List<Integer>): List<Rational>
{
  return xs.map(x => match SafeDiv(10, x) {
    DivideByZero => 0,
    q => q
  })

  verify "a zero divisor gives zero" {
    ([2, 5]) == [5, 2]
    ([0, 5]) == [0, 2]
  }
}
```

A .NET caller gets a `Result` with `MathError` from `SafeDiv` and a list from `Scale`. A restriction on the input itself belongs on a constrained alias (§2). See [the .NET adapter](language-reference.md#46-typed-net-calls) for a quantity check and a separate order rejection.

### Built-in error types

One error name resolves without an import or a declaration — don't redeclare it:

- **`ExternFault`** — the built-in error union every `extern` function carries, with the single variant `Unexpected(Extern: String, ExceptionType: String, Detail: String)`. When an extern's host implementation throws, the generated wrapper converts the exception into `ExternFault.Unexpected(...)`, so callers handle or propagate it exactly like any declared rejection. A bare-return extern like `Sha256(data: Bytes): Sha256Digest` therefore has the effective contract `Result<Sha256Digest, ExternFault>` (see the language reference for externs).

`DivisionError` is **not** a built-in. Division by zero — like arithmetic overflow and out-of-bounds list updates — is a **defect** (ADR-0009): it throws at runtime, never appears in a `rejects` contract, and has no error-union representation. Defects are programmer errors, disjoint from domain rejections; the verification tiers prove them unreachable rather than modelling them as outcomes.

## 6. Pure Functions

Most domain logic lives in `pure` functions. They take inputs, return outputs, and have no side effects.

```trulic ignore
pure AddItem(order: Order, item: LineItem): Order rejects OrderError {
  if (order.Items.Length >= 10) {
    reject OrderError.TooManyItems(order.Items.Length + 1, 10)
  }

  let lineTotal = item.UnitPrice * item.Quantity
  return order with {
    Items: order.Items.add(item)
    Total: order.Total + lineTotal
  }
}
```

Key patterns:

- `let` binds intermediate values
- `if` / `else if` / `else` statements and `cond ? a : b` values for [conditional logic](language-reference.md#421-conditional-statements-and-values)
- `match` for exhaustive pattern matching
- `return` for the success path, `reject` for the error path; a block has no implicit value

## 7. Verification Blocks

Verification blocks are executable specifications attached to functions. They prove both success and rejection paths. If a verification fails, the build fails.

```trulic ignore
pure AddItem(order: Order, item: LineItem): Order
  rejects OrderError
{
  // function body

  verify "Adding an item updates total and list" {
    (Order.Draft, LineItem.Standard) is {
      Items.Length: 2
      Total: 40.00
    }
  }
}
```

Verification syntax:

| Form | Meaning |
|------|---------|
| `(inputs) == value` | Result equals the expected value |
| `(inputs) is { Field: value }` | Result matches specific fields |
| `(inputs) rejects ErrorVariant` | Function rejects with this error member, and with the payload the row writes ([reference §6.1.3](language-reference.md#613-rejection-expectations)) |
| `(inputs) == value emits [...]` | Result equals value, and the call emits exactly these events in this order |
| `(inputs) is { Field: value } emits [...]` | Result matches the fields, and the call emits exactly these events |

Inputs reference shape examples by name (`Order.Draft`), and can use `with` to create variants inline:

```trulic ignore
verify "Submitted orders cannot be re-submitted" {
  (Order.Draft with { Status: OrderStatus.Submitted }, User.Standard)
    rejects InvalidStateTransition
}
```

**Verification obligations** — the [contract obligation rule](language-reference.md#661-contract-verification-obligations) and [owner and entry-domain rule](language-reference.md#outcome-owners-and-entry-domains) define the required evidence. [CC](language-reference.md#662-cyclomatic-complexity-cc) is the source measure with an optional project ceiling.

## 7a. Beyond `verify`: `verify … forall`

`verify` checks named rows — specific inputs against expected results. A `verify` block with `forall` states a claim over a **whole input domain**. Z3 answers it first, and a deterministic seeded sampler answers it when Z3 refuses:

| Block | Discharge | Badge | A pass means |
|-------|-----------|-------|--------------|
| `verify` | Executes each row against the compiled code | `verified` / `failed` | These enumerated cases hold |
| `verify … forall`, Z3 answers | The SMT solver (Z3), encoding `Integer → Int`, `Decimal/Rational → Real`, with distinct typed domains | `proven` | The claim holds for **every** input in the domain |
| `verify … forall`, Z3 refuses | The sampler | `sampled(N)` | Each assertion held on at least `N` samples. The claim still warns (`TRULIC3006`). |

A counter-example from either tier is `failed`. An unsupported generator leaves the claim `refused` (`TRULIC3008`). A completed sample that misses an assertion leaves it `unverified` (`TRULIC3007`). Add a direct example inside the domain or check the filter ([§6.10](language-reference.md#610-sampling-when-z3-refuses)).

A `verify … forall` block attaches to a function like `verify` and quantifies over its inputs. A `forall (...)` — on the same line as the block title — names the quantified variables; an optional `where` clause narrows the domain:

```trulic
pure Double(n: Integer): Integer
{
  return n * 2

  verify "concrete case" { (3) == 6 }
  verify "doubling equals self addition" forall (n) {
    (n) == n + n
  }
}
```

Use `where` to bound the universe, and the explicit `n: Integer` binding form to quantify over a type that isn't a parameter:

```trulic ignore
verify "non-negative input passes through unchanged" forall (n: Integer) where n >= 0 {
  (n) == n
}
```

### Refusal — "Refuse Rather Than Pretend"

The SMT tier only encodes what it can encode exactly. When a claim reaches an operation outside that tier — an unbounded collection fold, an unsupported quantified Real pattern, or a defect side-condition it cannot discharge — Z3 **refuses** it (`TRULIC3006`), and the sampler answers the same claim instead. A claim with samples that satisfy every assertion is `sampled(N)`, never `proven`, and the refusal still warns. When the sampler declines or cannot finish, the claim is **`refused`** (`TRULIC3008`), the fourth verification state (alongside `verified` / `failed` / `unverified`), warning-level by default. This is the "Refuse Rather Than Pretend" rule: Trulic never reports a proof it did not actually establish.

A Z3 refusal is the signal to bound the input — a `where` clause or a precondition that lands the claim back inside the tier — or to accept a sampled claim:

```trulic
pure ApplyDiscount(amount: Decimal, rate: Decimal): Rational
{
  return amount * (1.0 - rate)

  verify "10% off 100" { (100.00, 0.10) == 90.00 }
  verify "non-negative rate never inflates a non-negative amount" forall (amount, rate) where amount >= 0.0 && rate >= 0.0 && rate <= 1.0 {
    (amount, rate) <= amount
  }
}
```

Each assertion needs an input. After Z3 proves the goal, the verifier asks Z3 for an input to each assertion the samples missed.
An empty assertion gives `TRULIC3025`. Check its arguments, the filter and the function's checks.
The filter must return a Boolean on every input its binding types admit.
Only `false` excludes an input. A helper rejection leaves the claim unverified unless another input shows a failure.
A confirmed defect gives `TRULIC3026`. Both errors stop the build even with a severity override.
A contradiction between Z3 and the run gives `TRULIC3024`. Report that claim to the toolchain maintainers.
See [§6.9.7](language-reference.md#697-the-run-checks-z3s-answer).

The sampler refuses a raw `String` or `Bytes` binding, so a claim over one that Z3 refuses is `refused`. See [`examples/PropertyVerification.trulic`](../examples/PropertyVerification.trulic) and language-reference §6.9–6.10 for the full surface.

### When to use which

Start at `verify` and climb only when a claim earns it.

1. **Write `verify` rows first, always.** Use the [contract obligations](language-reference.md#661-contract-verification-obligations) and [owner and entry-domain rule](language-reference.md#outcome-owners-and-entry-domains) when choosing those rows.
2. **Add a `verify … forall` block when the property is a law over a domain.** A proof covers every assertion and the filter. An identity such as `(order, 0.0) == order.Total`, commutativity, monotonicity, an upper or lower bound. When the claim is not one call compared with one value, write it as a law: `assert it(total, weight, totalWeight) * totalWeight == total * weight` ([§6.9.8](language-reference.md#698-laws-assert)). Exact Rational arithmetic, guarded division, grids, comparisons, `if`, shape and entity equality, and timeline differences can discharge. A proof also discharges modeled defects: checked Integer overflow and explicit bounded conversion failures remain obligations.
3. **When a defect stops the proof, bound the claim before you accept a sample.** A defect Z3 reaches fails the claim with the input where it happens, once the run meets it there. `TRULIC3016` names the range a term left when Z3 cannot show such an input. A `where` clause or a `check` precondition usually lands the claim back in the tier, and a bound the code already writes counts too: a term on the right of `&&` is discharged under the left operand, and one on the right of `||` under its negation, so `x >= -1000 && x <= 1000 && x * x < 1000000` protects the product. [`examples/PropertyVerification.trulic`](../examples/PropertyVerification.trulic) shows `Double` proven with a bound.
4. **Accept `sampled(N)` only when the body is outside the tier for good.** An unsupported collection fold or civil calendar component. Exact division and grid selection may prove; refusal describes the actual unsupported obligation. The sampler keeps the claim written down and machine-checked. It is where a claim lands, never where it starts, and it is not a cheaper proof: a pass over a few hundred samples of an infinite domain is evidence, and the badge says `sampled(N)` so nobody reads it as more.
5. **Know the limits of each tier.** Use [`never rejects` or `rejects Kind`](language-reference.md#691-syntax) to check a rejection contract. Check payloads in concrete examples. A claim on a function that reaches an `extern` is `unverified` (`TRULIC3013`) and is not sampled. A raw `String` or `Bytes` field can prevent the sampler from drawing a record. A sample can use a fixed `Moment`. It gives no proof for every clock value.

The README module is the smallest worked case: `AmountDue` keeps its two rows, gains one identity claim Z3 proves for every `Order`. A proof can cover a record even when the sampler lacks a generator for a field.

### Checked proof artifacts

Run `trulic compile --report proofs=proofs` for the canonical SMT query,
its Z3 proof log and the check result. Keep the export outside `docs/generated/`.

1. Open `proofs/trulic-proofs/current.json`. Match `buildId` to the ID that the
   command prints and `sourceDigest` to the guide's revision. Without a match,
   use no proof for this build.
2. Check `buildStatus`. A failed build can still prove a different claim.
   A sampled, skipped, refused, failed or unverified claim has no artifact.
3. For each artifact, open `<buildId>/<artifact.directory>/` beside the
   manifest. Check the three files against `artifact.sha256`. Treat all
   unlisted files as historical or incomplete.

The [manifest schema](spec/proof-manifest.schema.json) describes the fields.
A request with no eligible proof fails and still lists the outcomes.
The export bypasses the proof cache. Z3 checks its own log for the primary
query only. [ADR-0035](adr/0035-opt-in-z3-proof-artifacts.md) explains the
assumptions, the separate defect-freedom check and the limits of this evidence.

### Check extra inputs for one rule

By default, `trulic compile` tries up to 1,000 extra inputs per project with the evaluator.
Run this command from the repository root to focus the search on the parcel fee and compare both engines.

```sh
trulic compile --explore-rule Examples.MutationStrengthened.ParcelFee --explore-budget 50 --explore-engines both
```

The search builds orders, texts, dates and a `Moment` from the [types of the rule](language-reference.md#input-values).
When a check relates several fields of a shape, the search starts from the records in the rows of the rule. Add an `example` to the shape if no row holds one.

The two engines can agree on a wrong fee. Keep an example for the exact threshold or a claim that states the expected price.
To run the same search on every build, set `verify.explore` in the project’s `trulic.json`.

```json
{
  "verify": {
    "explore": { "rule": "Examples.MutationStrengthened.ParcelFee", "budget": 50, "engines": "both" }
  }
}
```

If the build prints a `trulic compile replay` command, run it before you edit the rule.
Compare the original input with the smallest case the search found.
Write the expected answer from the business rule. The observed answer can contain the defect.
See [Replay a failure](language-reference.md#6102-replay-a-failure) for the possible results.

A build without a failure can still leave a rule unchecked. The front page of the guide names the rules that the build checked least.
Start with its first row and do its next step. See [Read the guide](language-reference.md#read-the-guide) for the order.

See [Explore extra inputs](language-reference.md#6101-explore-extra-inputs) for the controls and verdicts.

### Explore beyond a proven claim

Trulic proves that [`Abs`](https://github.com/trulic/trulic/blob/76a423806fe42e780b3ff0506f0c9290182678df/examples/PropertyVerification.trulic#L66-L81) returns every non-negative integer unchanged.
The example for `-5` also passes. What happens at the smallest integer?

Copy that version of `PropertyVerification.trulic` into an empty project. Run these commands there. Expect the second build to fail.

```sh
trulic compile --no-explore
trulic compile
```

The build reports overflows in `Double` and `Abs`. Run both replay commands. The replay for `Abs` confirms an overflow at `-9223372036854775808`.
The positive result exceeds the largest `Integer`. The proof still holds because its `where n >= 0` filter excludes this input.
The [current example](../examples/PropertyVerification.trulic) rejects that input with `IntegerError.ResultOutOfRange` before it changes the sign.
Run the same two commands on the current example. Both builds pass.

Exploration found [overflows in five rules](https://github.com/trulic/trulic/issues/2067) that passed their examples and claims.

### Upgrade from 0.4 to 0.5

**Keep the 0.4 results.** Build and test the application with the old packages.
Include `"json"` in `docs.formats` and run the 0.4 CLI's `compile` command.
For a workspace, compile at the root. After a successful build, copy `docs/generated/docs.json` to `accepted/docs.json` outside the generated folder.
Keep the old source and settings too.

**Preview with 0.5.** Leave the project on 0.4. [Install the new CLI separately](getting-started.md#standalone-cli).
Before publication, use the build from source or a [nightly](getting-started.md#previews-and-nightlies) that lists `migrate` in `--help`.
After publication, run `dotnet tool install Trulic.Cli --tool-path ./tools --version 0.5.0` from the parent of the project folder.
Call that executable directly. In a project that still pins 0.4, `dotnet trulic` runs the old CLI.

Run the preview in the Trulic project. For a workspace, repeat it in each member.
This example assumes the CLI is in `../tools` and the C# application is in `../Host`. Omit `--host ../Host` for callers inside the project.

```sh
../tools/trulic --version
../tools/trulic migrate --from 0.4 --to 0.5 --host ../Host
```

If the preview cannot parse or resolve the Trulic source, run `../tools/trulic check --errors-only` in the same folder.
Correct the source and preview again. For example, replace the date `"12/31/2025"` with `"2025-12-31"`.

The preview works offline and writes nothing. It lists C# locations and the related Trulic declarations, type references and calls.
The scan covers two C# changes.

| In 0.4 | In 0.5 | Action |
|---|---|---|
| A union with type cases such as `union Input(Request, Integer)` has a JSON converter called `InputWireForm`. | Its name is `__Trulic5InputWireForm`. | The CLI can rename a direct call such as `new global::Shop.Refunds.InputWireForm()` when both names resolve to the generated types. Review short names and other references. |
| C# accepts `ElapsedDays days = 30L`. | [Entry into an alias requires an explicit conversion](adr/0109-an-alias-is-entered-by-a-cast-in-csharp.md). | Decide how to handle invalid input. Use `ElapsedDays.Create(value)` to handle rejection. A cast can throw. |

A comparison can still compile and give a different result. In 0.4, `days == -1L` can put the number into `ElapsedDays` and throw.
In 0.5, C# can compare the underlying numbers without that check. Decide whether the application must reject the input first.

Review the proposed edits. If the preview offers a token, repeat the same command with `--apply` and that token to accept the edits.
If an input changes, preview again. The CLI leaves questions open and preserves examples, baselines, package versions and layout.
A new preview after the edit can still show questions.

The scan reads UTF-8 C# files under the project and host folders. It skips hidden folders, folder links, `bin`, `obj` and `node_modules`.
It uses the available source and the generated API. It does not evaluate MSBuild, restore dependencies or run the application.
External types, conditional code and project-specific imports can leave calls unresolved or invisible.
The CLI warns about unresolved names. One unresolved type can also hide calls in other files.
The scan cannot see inactive branches or model every overload.
Use one host at a time. Review the diff before you update the packages.

Exit 0 means the preview or edit succeeded. Exit 1 indicates source errors, an unsupported release pair, an expired preview or a scan or write failure.

**Update the project.** Resolve the questions. Set the CLI version in each `.config/dotnet-tools.json` and all Trulic package references to the same 0.5 version.
For a standalone library, use the [generator and runtime references](#156-release-a-domain-library-as-a-package) that a new library uses.
Run `dotnet tool restore` beside each manifest. For a local feed, [supply it to both restores](getting-started.md#local-feed).
Check `dotnet trulic --version`, rebuild the application and run its tests. Update the CLI that CI and the editor use too.

**Check the rules.** Run `dotnet trulic compile` in the project. For a workspace, use the 0.5 executable at the root.
Check these changes even when the preview finds no edits.

- [Exploration](#explore-beyond-a-proven-claim) now runs by default. The 0.4 starter passes its example for `Double(3)`, but doubling a large `Integer` can overflow.
  Follow the replay command in the report. The 0.5 starter uses `Rational`. Choose the range and type your rule requires.
- Use [ISO dates and times](language-reference.md#31-primitives) in source and at the application boundary.
  Check stored keys and snapshots that use [`.Text`](language-reference.md#312-string-semantics) for nested values.
- Split expressions that exceed the [nesting limit](language-reference.md#24-nesting-limit). Replace [forbidden text characters](language-reference.md#311-literals) in strings with escapes.
- Review the guide before you share it. [Source listings and links](getting-started.md#what-a-build-writes-and-what-it-overwrites) now require an explicit choice.
  Formulas, checks and examples can still reveal a rule. Check [schema changes](spec/doc-artifact.CHANGELOG.md) if a tool reads `docs.json`.

**Compare the results.** After a successful build, run `dotnet trulic compare accepted/docs.json docs/generated/docs.json` beside the updated manifest.
For a workspace without a root manifest, use the same 0.5 executable at the root.
Review [lost evidence, changed behavior and unmatched claims](#compare-the-evidence-of-two-builds) before you accept a new baseline.
The 0.4 file lacks dependency information. If the comparison cannot match claims, compile the old source separately with 0.5 and compare again.
If that build fails, keep the original evidence and review the differences by hand.

### Inspect one rule before an edit

In the [Orders example](../examples/Orders.trulic), checkout can pay a draft order.
To see the check on the amount and the rejections, run these commands from the workspace root.

```sh
trulic show Commerce.Orders.Order.Pay
trulic show Commerce.Orders.Order.Pay --review --json
```

Use a module name for its signatures and select a declaration for its evidence. Use a short name such as `Pay` when only one declaration matches.
For an ambiguous name, copy one of the selectors in the error. Quote a selector with parentheses, such as `'transition:Shop.Light.Go(Integer)'`.

| Option | What to look for |
|---|---|
| `--callers` | Direct calls in Trulic, separate from verification examples. Add the [application options](#trace-calls-from-a-net-application) to see possible .NET paths. |
| `--examples` | Authored examples and `forall` claims, with results when available. |
| `--obligations` | Required examples or routes and measured gaps in the evidence. |
| `--mutation` | How many changes the examples and other checks caught. |
| `--review` | All four views, linked decisions, open questions, reviews and approved expectations. |
| `--json` | Version 1 of the selected view, with the exact target and revision. |

The contract and authored examples come from the current source. A generated question asks the author to decide.
Its observed result describes the current rule. Only an author can state the expected result.
The guide can withhold protected details.

`show` runs no checks and writes no files. The default build produces Markdown.
For results and review status, add `"json"` to `docs.formats` in `trulic.json` and run `trulic compile`.
The command checks the guide against the source, settings, implementations, toolchain, disclosure, review records and cited files.
A change can leave all the evidence in a workspace stale. A link also needs the matching page and the exact anchor.

### Trace calls from a .NET application

Run `trulic map` in the domain project or workspace to list declarations and signatures from the current source.
The command needs no build and writes no files.

To see which discount checkout can call, select the managed application and the domain library from its output folder.
For example, with a Release build of `Checkout`, `Domain` and `Shop.Tests`, run:

```sh
trulic map --app Checkout.dll --assembly Domain.dll \
  --test Shop.Tests.dll --test-entry DiscountTests.Premium
```

- The production search starts at the executable entry point. Add a method with `--entry Shop.Checkout.Buy` for a library or a framework callback.
- Repeat `--assembly` for each helper library. Only the files you select participate. Use one file per assembly identity.
- The test search can also reach the production assemblies. Give each test assembly a `--test-entry`. A test runner can supply an empty `Main`, so the search starts only at the tests you name. Use a signature such as `'Shop.Checkout.Buy(System.Int64)'` to select an overload.
- Read one shortest path per rule in each search. A check such as `CanPay` has a separate path. The count of verification examples comes from the source.
- Use `--json` for version 1 of the report. It names each assembly and its digest, the roots, the rule revision and the exact target.
  The application revision covers all selected production assemblies. A test file has no effect on it.

A path is possible. Only an observation can tell you which branch ran.
`noPathFound` covers direct calls in the selected code. The search includes initializers and possible callbacks from method references. For an instance entry point, it includes each constructor of the type. Another consumer can call a library.
The search leaves framework and Trulic runtime internals outside its scope.
It reports `unknown` when it lacks a root or cannot resolve a path through dispatch, reflection or a missing assembly.
A known path stays visible even when another call is unknown.

Use a production domain library from the same source, settings, `impl` files and toolchain.
A comment edit can invalidate that match. An older library without method metadata or an `in-host` build gives no confirmed path.
The report is advisory. Run `trulic compile` to verify the rules.

### Compare the evidence of two builds

A build can pass with less evidence than before. In this rule for a shipping fee, the threshold moved to an imported function:

```diff
 pure Fee(kg: Integer): Integer {
-    return kg > 20 ? 12 : 5
+    return kg > Limit() ? 12 : 5

     verify "price" forall (kg) { (kg) == (kg <= 20 ? 5 : 12) }
 }
```

Add `"json"` to `docs.formats`, and keep the `docs.json` of a build that you accept. Compare a later build with it:

```sh
trulic compare accepted/docs.json docs/generated/docs.json
```

```text
Lost evidence (1)

  Shipping.Rates.Fee "price" forall (kg: Integer): (kg) == (kg <= 20 ? 5 : 12)
    Proven before, sampled on 200 inputs now. Held on 200 sampled case(s); Z3 refused to prove it: call to `Limit` reaches a function whose body is not visible in this module.
    The rule of Fee changed too.
    old: accepted/Shipping.Rates.md#/functions/Fee/forall/1  line 13
    new: docs/generated/Shipping.Rates.md#/functions/Fee/forall/1  line 15

Rules that changed: Shipping.Rates.Fee
1 lost, 0 changed, 0 unmatched. 3 claims kept their evidence, and 1 is new.
```

The report has three groups:

- **Lost evidence**: a claim that is gone, covers fewer inputs or has a weaker result; an outcome without its example; a new assumption; a mutation that no claim finds now.
- **Changed behavior**: the rule changed, and its claims expect another result for the same inputs.
- **Unmatched claims**: claims whose inputs have no known relation, or whose new expectation says less. The command does not guess.

A claim can change below its text. When a constant in the check of an alias changes, a law over that alias is about other values. The report names the constant, also when it belongs to a referenced project.

The command exits with 1 for lost evidence or an unmatched claim. When you accept the change, replace the kept file.
[ADR-0111](adr/0111-compare-evidence-by-the-claim.md) gives the reasons.

## 8. State Machines

A `transitions` block declares a state machine on the type whose value is the state. This is declarative: you specify which transitions are legal, what checks apply, and what fields update.

When the host owns the status column, put the block on the union. The whole union value is the state, and no carrier shape is needed:

```trulic
union DeletionStatus {
  NotAttempted
  DeletionCandidate
  Deleted
  Failed

  transitions {
    init NotAttempted

    MarkForReview: NotAttempted => DeletionCandidate
    InvalidateReview: DeletionCandidate => NotAttempted
    Succeed: DeletionCandidate => Deleted
    Fail: DeletionCandidate => Failed

    never ever Deleted => Failed because "a late failure never undoes a deletion"

    verify "review" {
      InvalidateReview(DeletionCandidate) == NotAttempted
    }

    verify "outcomes" {
      Succeed(NotAttempted) rejects NotAllowed
    }
  }
}
```

When the rules read other fields, put the block on the shape or entity and name the state field:

```trulic ignore
shape Order {
  // ... fields ...

  transitions on Status {
    using [Moment]

    Confirm: Draft => Confirmed

    Pay(amount: Money): Confirmed => Paid
      check amount == Total rejects OrderError.InvalidPayment(Total, amount)
        because "Payment must match the order total"
      with { Audit.UpdatedAt: Some(Moment) }

    Cancel(reason: String): [Draft, Confirmed] => Cancelled(reason)
      with { Audit.UpdatedAt: Some(Moment) }

    never Draft => Shipped because "Cannot ship from draft"
    never Cancelled => Confirmed because "Dead orders cannot be reactivated"
  }
}
```

The [Orders example](../examples/Orders.trulic) checks a failed payment, a second payment and shipment in one history.
In a copy, change the expectation on `then Ship()` from `OrderStatus.Shipped` to `OrderStatus.Paid`.
Run `trulic compile`. The build fails and still writes the [offline guide](language-reference.md#read-a-recorded-history).
Select **Ship** to see the failed `Status` check at step 5. The order reached Shipped. Step back to see why the first payment left it in Draft.
Use `trulic compile --explore-rule Commerce.Orders.Order` to [try other histories](language-reference.md#6105-explore-transition-histories).
Check the draft against the rule before you supply the expected results.
Use `then` to act on the state that the previous step returned. Use `and` to observe it.
After a rejection, the next step sees the state from before the failed attempt.

- Each transition becomes a method of the generated `{Type}Transitions` class, which also has `IsTerminal(state)`
- `Name: From => To` is one arrow; `Name(params) { ... }` holds several
- `init` is the entry: `init State`, or the source of a creation arrow (`Create: init => Draft`)
- A state the transition lists no arrow from is refused with `NotAllowed`, which a verify row asserts as `rejects NotAllowed`
- `[Draft, Confirmed]` allows multiple source states
- `check` validates preconditions before the transition occurs
- `with` applies field updates atomically with the state change
- `never A => B` claims that no arrow goes from `A` to `B`, and `never ever A => B` claims that no route of any length does; the build fails when a claim is false
- `using` declares capabilities available to all transitions in the block

## 9. Decision Tables & Rounding

**Decision tables** map input patterns to outputs. A `match` over two or more inputs is one, and it fits business rules with combinatorial logic. An input is a name or a field path, and each input runs once, from left to right.

```trulic ignore
pure ShippingFee(zip: ZipCode, subtotal: Money): Money
{
  return match (zip, subtotal) {
    ("90210", _)        => 15.00
    ("10001", >= 100.00) => 0.00
    ("10001", _)        => 8.00
    (_, _)              => 10.00
  }

  verify "Shipping fee grid" {
    ("90210", 20.00)  == 15.00
    ("10001", 120.00) == 0.00
    ("10001", 30.00)  == 8.00
    ("30301", 30.00)  == 10.00
  }
}
```

Patterns support exact values, wildcards (`_`), and comparison guards (`>=`, `<=`, `>`, `<`), also with a negative number: `< -1`. A row can give `reject E.Kind` where the `match` is the whole value of a `return` or a `let`. Code that still uses the retired `table` keyword gets `TRULIC2225`; `trulic compile fix` rewrites it.

**Rounding** — division can be decorated with a rounding strategy and precision:

```trulic ignore
pure SplitBill(total: Money, guests: Quantity): Money {
  return total / guests rounded HalfUp to 2
}
```

Available rounding modes: `Ceiling`, `Floor`, `HalfUp`, `HalfDown`, `HalfEven`, `Truncate`, `Away`.

## 10. Contextual Functions & Capabilities

When a function needs system data like the current time or a correlation ID, declare it as `contextual` with a `using` clause.

```trulic ignore
contextual RecordPayment(order: Order, amount: Money): Order
  rejects OrderError
  using [Moment, CauseId]
{
  if (amount != order.Total) {
    reject OrderError.InvalidPayment(order.Total, amount)
  }

  return order with {
    Status: OrderStatus.Paid
    Audit.UpdatedAt: Some(Moment)
  }

  verify "Records payment timestamp" {
    (Order.Confirmed, 50.00, Moment: "2026-01-15T10:00:00Z", CauseId: "10000000-0000-0000-0000-000000000001")
      is { Status: OrderStatus.Paid }
  }
}
```

- `Moment` provides a frozen timestamp (not a live clock)
- `CauseId` provides a correlation identifier
- Capabilities are supplied by the host at the call boundary
- Name a capability on the row with a label such as `Moment:`. Calls in the expectation inherit the [row values and defaults](language-reference.md#612-the-it-subject-adr-0012).

Contextual functions remain deterministic — the same inputs always produce the same outputs.

## 11. Domain Events & Projections

A function uses `emit`. A command or fact arrow uses one `emits` clause per event.
A verification row can check the ordered list with `emits [...]`. On a row of facts this selects live delivery.
See [command events](language-reference.md#73-transitions-and-events) for the host API.

```trulic ignore
union OrderEvent {
  OrderSubmitted(OrderId: Uuid, CustomerId: Uuid, At: Instant)
  PaymentCaptured(OrderId: Uuid, Amount: Money, At: Instant)
}

contextual SubmitOrder(order: Order): Order
  rejects OrderError
  using [Moment]
{
  match order.Status {
    Draft => {
      emit OrderEvent.OrderSubmitted(order.Id, order.CustomerId, Moment)
      return order with { Status: OrderStatus.Submitted }
    }
    _ => reject OrderError.InvalidStateTransition("NonDraft", "Submitted")
  }

  verify "Submit emits OrderSubmitted" {
    (Order.Draft, Moment: "2026-01-20T12:00:00Z")
      == Order.Draft with { Status: OrderStatus.Submitted }
      emits [
        OrderEvent.OrderSubmitted {
          OrderId: "11111111-1111-1111-1111-111111111111"
          CustomerId: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"
          At: "2026-01-20T12:00:00Z"
        }
      ]
  }
}
```

### Follow a capture across machines

In [Fulfilment](../examples/Fulfilment.trulic), payment 2 belongs to order 1.
`PaymentEvent by OrderId` selects order 1. Its arrow emits `OrderEvent.Paid`.
Only `Paid: init => Pending` starts the shipment. `Cancelled: init => unchanged` leaves an absent shipment absent.

Put the other instances in `given` on the command row. List their final states and any new instances in `expect`.
Change the first key to `PaymentId` and run `trulic compile`.
The history fails because order 2 receives the event. The [Flows page](generated/FLOWS.md) shows which instances the run selected.
A history checks this example. Other starting states can take other routes.

Use the [generated transaction](language-reference.md#keyed-facts-and-transactions) in a single host.
Supply a consistent snapshot. Commit the batch of states and outgoing events atomically.
A rejection leaves the host with no batch. The host supplies facts to groups without `by` separately.

### Read models

**Read models** fold events into read-side state. A read model is a shape whose `transitions` block takes the event union's facts, in a group headed by the union's name: each event is a fact, and every arrow starts from `_`, the one state of the whole record.

```trulic ignore
shape CustomerDashboard {
  CustomerId: Uuid
  OrdersSubmitted: Integer
  TotalPaid: Money
  LastActivityAt: Option<Instant>

  transitions {
    init {
      CustomerId: Uuid.Empty
      OrdersSubmitted: 0
      TotalPaid: 0.00
      LastActivityAt: None
    }

    OrderEvent {
      OrderSubmitted evt: _ => with {
        CustomerId: evt.CustomerId
        OrdersSubmitted: OrdersSubmitted + 1
        LastActivityAt: Some(evt.At)
      }
      PaymentCaptured evt: _ => with {
        TotalPaid: TotalPaid + evt.Amount
        LastActivityAt: Some(evt.At)
      }
      InventoryReserved: _ => unchanged
    }
  }
}
```

- `init { … }` seeds the record; no field is in scope there
- each fact's head is a pattern, as a `match` arm's is: `Variant evt` binds the whole value, `Variant(amount)` a payload field; a `with` reads the record's fields by name
- every variant of the union needs an arrow with no `when` guard (`TRULIC2029`); `_ => unchanged` keeps the record
- the generated `CustomerDashboardTransitions` class has `Initial`, `Apply` and `Replay`

## 12. Traits

Traits define polymorphic contracts — a set of fields that multiple shapes can satisfy.

```trulic ignore
trait Billable {
  Total: Money
}

shape Order : Billable {
  // ... must include Total: Money
}

shape Invoice : Billable {
  // ... must include Total: Money
}
```

Functions can accept traits to operate on any conforming shape:

```trulic ignore
type Rate: Decimal
  check value >= 0.0 && value <= 1.0 rejects InvalidRate("Rate must be between 0.0 and 1.0")

pure ApplyDiscount(item: Billable, rate: Rate): Money {
  return item.Total * (1.0 - rate)
}
```

When a trait field name differs from the shape's field, use `implement` to map them:

```trulic ignore
shape Subscription : Billable {
  MonthlyRate: Money

  implement Billable { Total = MonthlyRate }
}
```

## 13. Generic Types

Shapes and unions can be parameterized with type variables.

```trulic
shape Page<T> {
  Items: List<T>
  PageNumber: Integer
  PageSize: Integer
  TotalCount: Integer
}

shape ApiResult<T> {
  Data: Option<T>
  Message: String
}
```

Construct generic types by specifying the type argument:

```trulic ignore
shape Product {
  Sku: String
  Name: String
}

pure FirstPage(products: List<Product>): Page<Product> {
  return Page<Product> {
    Items: products
    PageNumber: 1
    PageSize: 50
    TotalCount: products.Length
  }
}
```

## 14. Tags & Governance

Tags describe data classification and ownership. Marker tags can also control propagation and redaction.

```trulic
tag PII propagates
tag Secret propagates
tag Credential redacts
tag Public

tag DataOwner {
  Team: String
  Contact: String
}
```

- Use `propagates` to track the tag when a result depends on the input.
- Use `redacts` to hide values in the guide, in the hints and counterexamples of a build, and in the text of a record, a case or a command. Each always hides `@Secret`.
- Replace `blocks [...]` with `redacts`. Keep `propagates` before `redacts` if present.
- Use constants for structured tag arguments on shape and entity fields and on function and transition parameters. See [§9.2](language-reference.md#92-applying-tags).

A tag on the function protects the rule. The same tag on a parameter protects the value.
Here the guide shows the result counts for `Review` and hides the threshold, even with embedded source.

```trulic emit
module Risk.Policy

tag TradeSecret redacts

/// Decides whether a payment needs manual review.
@TradeSecret
pure Review(amount: Integer): Boolean {
  return amount > 5000

  verify "boundary" {
    (5000) == false
    (5001) == true
  }
}
```

You can use `@Secret` in the same position. Keep the threshold out of prose and public examples.
See [what the guide retains](language-reference.md#96-generated-documentation-governance-406).

Apply tags to shapes, fields, and function parameters:

```trulic
tag DataOwner {
  Team: String
  Contact: String
}
tag PII propagates
tag Secret propagates redacts

type Email: String

@DataOwner(Team: "Compliance", Contact: "dpo@example.com")
shape User {
  Id: Uuid

  @PII
  Email: Email

  @Secret
  PasswordHash: String
}
```

A verify row checks values, not tags. The guide shows where each tag flows, and a return tag such as `: @Public String` makes the compiler check that a result is clean ([reference §9.4](language-reference.md#94-governance-verification)).

---

## 15. Boundary Patterns

Some domain rules depend on facts that Trulic functions cannot compute themselves — uniqueness across an aggregate boundary, an authorization check against an identity service, an availability lookup. These facts require I/O, and the closed capability set contains only `Moment`, `CauseId`, and `Collation`. The patterns in this section show how the host supplies the missing data so the rule itself still lives in Trulic.

The [subscription billing sample](../samples/subscription-billing/README.md) uses them together in one application: an ASP.NET Core API with PostgreSQL, a scheduler and an outbox.

### 15.1 Preconditions for Cross-Aggregate Facts

Uniqueness, authorization, availability, rate limits, and fraud signals cannot be expressed inside a `pure` or `contextual` function because their lookups are outside the closed capability set. The canonical pattern is:

**The host pre-computes the fact and passes it as an input; the rule itself lives in Trulic as a `check`.**

When a function depends on multiple facts, they are grouped into a `Preconditions` shape per function.

```trulic ignore
shape CustomerPreconditions {
  EmailUnique: Boolean
  AddressValid: Boolean
  CustomerBelowDailyLimit: Boolean
}

pure CreateCustomer(
  email: Email,
  name: String,
  pre: CustomerPreconditions
): Customer
  rejects CustomerError
  check pre.EmailUnique
    rejects CustomerError.EmailTaken
    because "Customer emails must be globally unique (Policy #14)"
  check pre.AddressValid
    rejects CustomerError.InvalidAddress
  check pre.CustomerBelowDailyLimit
    rejects CustomerError.DailyLimitExceeded
{
  return Customer { Email: email, Name: name }
}
```

The rules stay in Trulic with `because` rationale, closed rejection set, and verify obligations. The lookups stay in the host:

```csharp
// Host orchestration
var pre = new CustomerPreconditions(
    EmailUnique: !await db.Customers.AnyAsync(c => c.Email == email),
    AddressValid: await addressService.ValidateAsync(address),
    CustomerBelowDailyLimit: await rateLimiter.CheckAsync(customerId));

var result = CustomersFunctions.CreateCustomer(email, name, pre);
```

#### When to use this

- Any rule whose truth value depends on data outside the aggregate being decided on.
- Any rule that needs an I/O capability Trulic does not provide (database, network, filesystem).
- Any rule a security or compliance reviewer must trace through the spec — bundling it in a host service hides it.

#### When *not* to use this

- The rule is computable from the inputs themselves. Use a normal `check` predicate.
- The fact is a capability Trulic provides (e.g. "now is past expiry" — use the `Moment` capability instead).

#### Verification

`Preconditions` shapes are ordinary Trulic shapes, so verification works without ceremony — tuple inputs feed the function under verification:

```trulic ignore
verify "Rejects when email is taken" {
  ("a@b.com", "Alice", CustomerPreconditions { EmailUnique: false, AddressValid: true, CustomerBelowDailyLimit: true })
    rejects CustomerError.EmailTaken
}
```

The spec is fully testable without any host integration.

### 15.2 Time-Based Rules and Scheduled Triggers

A trial expires after 30 days. A subscription renews at the end of its period. No person asks for that, because time triggers it.

**Trulic says when an action is due and what it does. The host wakes up, finds the rows and saves the results.**

```trulic emit
module Guide.Trials

union TrialStatus { Active, Expired, Cancelled }

error TrialError { NotDue(DueAt: Instant) }

entity Trial {
  Id: Uuid
  ActivatedAt: Instant
  Status: TrialStatus

  transitions on Status {
    using [Moment]

    init Active
    Cancel: Active => Cancelled

    Expire: Active => Expired
      check Moment >= ExpiresAt(ActivatedAt) rejects TrialError.NotDue(ExpiresAt(ActivatedAt))

    verify "a trial expires once, after thirty days" {
      Expire(Trial.Started, Moment: "2026-01-30T23:59:59Z") rejects TrialError.NotDue("2026-01-31T00:00:00Z")
      Expire(Trial.Started, Moment: "2026-01-31T00:00:00Z") is { Status: TrialStatus.Expired }
      then Expire(Moment: "2026-01-31T00:00:00Z") rejects NotAllowed
      Cancel(Trial.Started, Moment: "2026-01-02T00:00:00Z") is { Status: TrialStatus.Cancelled }
      then Expire(Moment: "2026-01-31T00:00:00Z") rejects NotAllowed
    }
  }

  example Started {
    Id: "11111111-1111-1111-1111-111111111111"
    ActivatedAt: "2026-01-01T00:00:00Z"
    Status: TrialStatus.Active
  }
}

pure ExpiresAt(activatedAt: Instant): Instant {
  return activatedAt + Duration("P30D")

  verify "thirty days" {
    ("2026-01-01T00:00:00Z") == "2026-01-31T00:00:00Z"
  }
}
```

`ExpiresAt` is a function of its own because it has two users. The transition refuses an early call with it, and the host saves its result in a column to find the rows:

```csharp
// Each hour, in a BackgroundService. TrialRow is a class of the host with a row version (§15.4).
var now = clock.GetUtcNow();
foreach (var id in await db.Trials.Where(row => row.ExpiresAt <= now).Select(row => row.Id).ToListAsync())
{
    try
    {
        await using var scope = scopes.CreateAsyncScope();
        var trials = scope.ServiceProvider.GetRequiredService<TrialDb>();
        var row = await trials.Trials.SingleAsync(each => each.Id == id);
        var expired = TrialTransitions.Expire(row.Restore().Value, now);
        if (!expired.IsOk) continue;
        row.Update(expired.Value);
        await trials.SaveChangesAsync();
    }
    catch (Exception error)
    {
        log.LogError(error, "Could not expire the trial {Id}. The next round tries again.", id);
    }
}
```

- **The query only selects candidates.** A customer can cancel after the query, and a queue can deliver a message twice. The loop loads each row again, so the transition sees the saved state and refuses both. When the cancellation comes between that load and the save, the row version stops the save.
- **Each row has its own context.** A row that fails a check or a save does not stop the others.
- **The host owns the cadence, the query and the retries.** None of them is a rule, so none of them needs Trulic.
- **An entity can have more than one scheduled action.** Let one function return the next action and its time, as [`NextStepOf`](../samples/subscription-billing/Billing/Subscriptions.trulic) does for a renewal, a new payment attempt and a final cancellation. One column and one query then serve all of them.

#### "Thirty days" and "one month" are different types

`Duration("P30D")` above is a `Duration`: an exact count of ticks, so it means the same
thing wherever it is added, and a `forall` claim over it is proven. "One month" is not
that. It means something only against a calendar, and what it means depends on
the day it is added to — so it is a `CalendarDuration`, it shifts a `Date` or a
`LocalDateTime` through `a.plus(span)` or `a.plusClamping(span)` rather than through
`+`, and Z3 refuses a `forall` claim over any of those, so it is at best
sampled. Keep the `verify` rows:
they execute.

Write "thirty days" when the rule means thirty days. Write
`CalendarDuration.Months(1)` when it means the same day next month — and then
choose between the two members, because 31 January has no same-day next month
and that is the whole reason there are two. [Language reference
§3.1](language-reference.md) states the split, the two answers, and the laws
that apply to each operation.

For a recurring rule, pass the schedule to the function as data. The host decides when to run it.

### 15.3 Accumulating Boundary Validation

§15.1 covers the facts the host *gathers* before calling Trulic. This section covers the other half of the boundary: how the host *wraps raw input on its way in*. The domain core validates fail-fast — the first invalid value stops construction. A UX form, an API endpoint, or a CSV import needs the opposite: **every** error at once, anchored to where it occurred.

Generated boundary parsers offer two entry points.

- `Parse(input) → ParseResult<T>` — all errors at once (accepts raw data or an `Input<T>`).
- `ParseInput(raw) → Input<T>` (and `Input.From<T>(raw)`, `JsonSerializer.Deserialize<Input<T>>(json)`) — supplied-field validation for partial forms without a domain value.

The `input` is framework-agnostic untyped data — an `IReadOnlyDictionary<string, object?>` for a shape, `object?` for a scalar alias, `IReadOnlyList<object?>` for a list. JSON deserializers, form collections, and CSV rows all map onto it. Values may be boxed CLR primitives (as Newtonsoft, form, and CSV layers produce) or `System.Text.Json.JsonElement` (as `System.Text.Json` produces when deserializing to `object`) — the generated parser unwraps `JsonElement` scalars, objects, and arrays automatically. Numeric boundary conversion is exact. Boxed integers and supplied Decimal values retain their value; boxed float/double values are rejected as `InvalidFormat`, including integral ones. JSON number tokens retain their original text until exact conversion. Integer and Decimal fields reject values they cannot represent exactly. Rational fields accept exact decimal or fraction text; canonical output is fraction text, or whole-number text when the denominator is one. Exponent text is unsupported. No conversion recovers information lost before the boundary.

#### The contract

A `ParseError` carries a structural **`Path`**, a stable **`Code`**, an optional **`Message`**, and an optional **`Meta`** payload. The wire schema covers completed parses. A completed `ParseResult` carries a `Value` if and only if its `Errors` list is empty. The full contract — schema, path format, error-code vocabulary, draft-mode rules, accumulation order — is locked in `docs/spec/parse-result.schema.json`, versioned in `docs/spec/parse-result.CHANGELOG.md`, with the code vocabulary in `docs/parse-codes.md`.

**Paths** mirror the language's deep-path syntax (language-reference §5.2) and use the field names verbatim by default (`"pascal"`): `""` is the root, `Email` a field, `Items[1].Quantity` a list element's field, `Tags["region"]` a map entry. Set `{ "boundary": { "casing": "camel" } }` in `trulic.json` to emit camelCase JSON keys and camelCase `ParseError.Path` segments (`email`, `items[1].quantity`). If two fields normalize to the same wire name, analysis rejects both declarations with `TRULIC2198`; an invalid `boundary` setting fails with `TRULIC4022`.

**Accumulation order** is deterministic: declaration order of fields, depth-first through nested shapes, index order through lists, lexicographic key order through maps. Cross-field shape-level checks accumulate *after* all per-field checks for that shape.

**Absent vs null.** For an `Option` field, `null` ≡ absent ≡ `None` — a present-but-null key and an omitted key are indistinguishable and both bind to `None`. This is the v1 boundary contract, matching how mainstream JSON serializers render an unset optional as an explicit `null`. (PATCH-style *clear-vs-leave-unchanged* is a distinct concern, not expressible through this collapse.) For a **required** field, `null` and absent likewise carry the same code — `MissingRequired`; they differ only in draft mode (see below).

Consider:

```trulic
type Sku: String
type Quantity: Integer
type Email: String
type Money: Rational

shape LineItem {
  Sku: Sku
  Quantity: Quantity   // type Quantity: Integer check value > 0 rejects InvalidQuantity
}

shape OrderForm {
  Email: Email                  // typed alias — failing its check yields InvalidEmail
  Items: List<LineItem>         // nested shapes, index-anchored
  Subtotal: Money
  Total: Money
  check Total >= Subtotal       // references two fields — a cross-field check
    rejects InvalidTotal
    because "Total cannot be less than subtotal"
}
```

For the input `{ Email: "nope", Items: [{ Sku: "OK", Quantity: 0 }], Subtotal: 50, Total: 10 }`, `Parse` returns **every** per-field failure, in order:

```json
{
  "IsSuccess": false,
  "Errors": [
    { "Path": "Email",             "Code": "InvalidEmail" },
    { "Path": "Items[0].Quantity", "Code": "InvalidQuantity" }
  ]
}
```

`InvalidEmail` and `InvalidQuantity` come from the typed aliases `Email` and `Quantity`. The code for a failed `check` is resolved **name-first**: a recognized standard name or the `Invalid<AliasName>` family is emitted verbatim; otherwise, for a single-subject check, an unambiguous predicate shape *rescues* a would-be `Custom:` to a standard code (a numeric range → `OutOfRange`, a `.Length` bound → `InvalidLength`, a required non-empty list → `EmptyList`); anything else is `Custom:<Kind>`. The full rule is in `docs/parse-codes.md`.

The cross-field `Total >= Subtotal` check is **deferred until the fields it references have parsed**: it runs only once `Total` and `Subtotal` are both present and well-formed. A failure on an *unrelated* field (a malformed `Email`) does **not** suppress it — you still see the totals violation in the same pass. When the referenced fields are well-formed but the invariant fails, it surfaces as a single root-anchored error:

```json
{ "IsSuccess": false, "Errors": [
  { "Path": "", "Code": "Custom:InvalidTotal", "Message": "Total cannot be less than subtotal" }
] }
```

`InvalidTotal` is a cross-field kind (not a typed-alias one, and cross-field checks are never predicate-inferred), so it surfaces as `Custom:InvalidTotal`.

**Unions** are encoded internally-tagged: `{ "$type": "Card", "Number": "…" }`. The `$type` value selects the variant; payload fields sit beside it. The variant name is synthesized into the error path (`payment.Card.Number`), and a missing or unknown `$type` is an `UnknownUnionTag` at the union's path with `Meta.availableTags` listing the legal variants. An `error` has the same form.

#### Conforming by hand

This partial C# example shows how a host can collect errors by hand. It omits the item and amount parsers.

```csharp
public static ParseResult<OrderForm> Parse(IReadOnlyDictionary<string, object?> input)
{
    var errors = new List<ParseError>();

    // Per-field, in declaration order.
    Email email = default;
    if (!input.TryGetValue("Email", out var rawEmail) || rawEmail is null)
        errors.Add(new ParseError("Email", "MissingRequired"));
    else if (rawEmail is not string s || !IsEmail(s))
        errors.Add(new ParseError("Email", "InvalidEmail"));   // PII field: no value in the error
    else
        email = new Email(s);

    // ... Items (index-anchored, recursing into LineItem.ParseAt), Subtotal, Total
    //     (each sets an ok-flag, e.g. subtotalOk / totalOk, on success) ...

    // Cross-field check runs once the fields it references have parsed.
    if (subtotalOk && totalOk && !(total >= subtotal))
        errors.Add(new ParseError("", "Custom:InvalidTotal", "Total cannot be less than subtotal"));

    return errors.Count == 0
        ? ParseResult.Success(new OrderForm(email, items, subtotal, total))
        : ParseResult.Failure<OrderForm>(errors);
}
```

Note the `@PII` discipline: an error for a PII-tagged field never carries the offending value in `Message` or `Meta` — and redaction **propagates through the subtree**, so a malformed value inside a `@PII` nested shape, list, or map is redacted too (its path and code remain, the value does not).

#### Partial forms with `Input<T>`

`Input<T>` is for in-progress form input — the user has not filled every field yet, but each *supplied* field must already be valid. `T.ParseInput(raw)`, `Input.From<T>(raw)`, and `JsonSerializer.Deserialize<Input<T>>(json)` always produce an `Input<T>`. It **skips** `MissingRequired` for **absent** fields, every cross-field check, and any check on an absent field; it **enforces** every check on supplied fields, nested-shape validation (recursively), and union discriminator validation. An **explicit `null`** on a required field is *not* an unfilled field — it is an affirmatively-sent invalid value, so it is reported as `MissingRequired`.

Inspect `input.Raw` to read the original input, `input.Errors` or `input.ToErrorMap(...)` for supplied-field failures, and `input.IsValid` to check whether supplied fields are clean. A dictionary key lookup distinguishes an omitted field from a field supplied as zero. Optional null and omission both bind to `None` during full parsing.

An empty error list alone cannot authorize an action. A partial form can omit
required fields. An [untouched result](language-reference.md#46-typed-net-calls)
has no value. Use `IsSuccess` on the full parse before you read `Value`.

Call `input.Parse()` or `T.Parse(input)` to run the full creation parser, including required-field and cross-field checks. Both entry points run the same parser and return the same `ParseResult<T>`. Keep the host input unedited between calls. The generated parser retains the contents of sequences and JSON elements it consumes. Host-supplied generic element parsers must support both partial and full parsing on the input they receive.

For the partial input `{ Email: "nope" }`, `OrderForm.ParseInput(raw)` reports only the supplied-field failure — the missing `Items`, `Subtotal`, `Total` and the cross-field check stay silent until `Parse()`:

```json
{ "IsValid": false, "Errors": [ { "Path": "Email", "Code": "InvalidEmail" } ] }
```

#### With generated parsers

The generated type exposes `Parse(object?)`, `Parse(Input<T>?)`, and `ParseInput(object?)` as `static` members. An enum exposes them on its boundary companion.

```csharp
ParseResult<OrderForm> direct = OrderForm.Parse(rawInput);

Input<OrderForm> form = OrderForm.ParseInput(rawInput);
// Or: Input<OrderForm> form = JsonSerializer.Deserialize<Input<OrderForm>>(json)!;
if (form.IsValid)
{
    ParseResult<OrderForm> created = form.Parse(); // same as OrderForm.Parse(form)
    if (created.IsSuccess)
        Save(created.Value);
}
```

**Migrating from `Draft<T>` / `ParseDraft`:** Replace `T.ParseDraft(raw)` with `T.ParseInput(raw)` (or `Input.From<T>(raw)`), replace `draft.Value.Input` with `input.Raw`, check `input.IsValid` / `input.Errors` directly instead of `ParseResult<Draft<T>>`, and replace `draft.Value.Validate()` with `input.Parse()` or `T.Parse(input)`.

#### Host integration

An ASP.NET Core application uses `Trulic.AspNetCore`. The package runs the generated creation parser on a request, so an endpoint only runs with a valid value.

```sh
dotnet add package Trulic.AspNetCore
```

Set `"boundary": { "casing": "camel" }` in `trulic.json` when the clients send `email` and not `Email`.

**Minimal APIs.** Take a `Parsed<T>`:

```csharp
app.MapPost("/orders", (Parsed<OrderForm> form) => Save(form.Value));
app.MapGet("/orders/{id}", (Parsed<OrderId> id, Parsed<Channel>? channel) => Find(id.Value, channel?.Value));
```

A type that one text can hold, such as an ID, comes from the route or the query string by the name of the parameter. Any other type comes from the JSON body, or from the query string and the route for a `GET`, `HEAD`, `DELETE` or `OPTIONS` request. A nullable parameter accepts a request without the value. For a record, that is a request with none of its fields.

In a query string, the name of the parameter can stand before the name of a field. For a parameter `query`, both `page=2` and `query.page=2` give the field `page`. A request uses one form for all fields of the parameter.

`Parsed<T>` finds its value itself, so it takes no attribute such as `[FromQuery]`. The parameter has the name that the route or the query string uses.

**MVC and Razor Pages.** Add the binding once, and take the generated type itself:

```csharp
builder.Services.AddControllers().AddTrulic();

[HttpPost("orders")]
public IActionResult Create(OrderForm form) => Save(form);
```

The errors go to `ModelState`. With `[ApiController]`, a request with an error gets its response before the action runs. The attributes of MVC, such as `[FromQuery(Name = "from")]` and `[Required]`, work as for each other type.

**The response.** Both give the status 400 with every error of the request, in the format of `ValidationProblemDetails`:

```json
{ "status": 400, "errors": { "email": ["InvalidEmail"], "items[0].quantity": ["InvalidQuantity"] } }
```

The text of an error is its code, because a message can change between versions. One option gives the messages to each `Parsed<T>` and to each action:

```csharp
builder.Services.Configure<TrulicOptions>(options => options.ErrorText = error => error.Message ?? error.Code);
```

A handler that calls a parser itself gives the same function to `ToValidationProblem` or `ModelState.Merge`, which do not read the option.

A request can only create. An order that states `Paid` gets `InvalidInitialState`, even if a repository can restore the same data (§15.4).

**Forms.** Each field name is a path, such as `items[0].quantity`, and an empty text is no value. The names of a form and a query string ignore the case of the letters. The names of a JSON body do not.

An MVC action can take an `Input<OrderForm>` to accept a form with missing fields. With `[ApiController]`, state the source, because an action takes a type from the body by default. An error in a supplied field still gives the status 400:

```csharp
[HttpPost("orders/draft")]
public IActionResult Draft([FromForm] Input<OrderForm> form) => Save(form);
```

A Minimal API reads the form itself:

```csharp
app.MapPost("/orders/draft", (IFormCollection form) =>
{
    var input = OrderForm.ParseInput(form.ToRawInput());
    return input.IsValid ? Results.Ok() : input.Errors.ToValidationProblem();
});
```

A page that calls a parser itself adds the errors with `ModelState.Merge(result.Errors, prefix: "order")`.

Four limits:

- A form cannot say that a list inside a record is empty. An absent list gives `MissingRequired`.
- The body needs one generated type. A C# record that holds one is read by the JSON converter, which stops at the first error. Make a shape for the whole body.
- The OpenAPI document of ASP.NET Core does not show the fields of a generated type. For a Minimal API it lists the status 400, but no `Parsed<T>` from the route or the query string. For an action, add `[ProducesResponseType<ValidationProblemDetails>(400)]`.
- [`openapi.json`](#describe-the-errors-in-openapi) describes the errors of one type. The error of a value from the route or the query string has the name of its parameter.

**Another framework.** `Trulic.Runtime` refers to no web framework. `ParseResult.ToErrorMap()` groups the errors by path for any response. The text is the message, or the code when there is no message. `ToErrorMap(error => error.Code)` always gives the code.

#### Describe the errors in OpenAPI

A client of the endpoint sees a validation problem but cannot see which errors to expect. Add `"openapi"` to the documentation formats, and the build writes them to `docs/generated/openapi.json`:

```json
{ "docs": { "formats": ["markdown", "openapi"] } }
```

The file has a response for each type that a host can parse. Refer to it from the OpenAPI document of the API:

```json
"responses": {
  "400": { "$ref": "docs/generated/openapi.json#/components/responses/Shop.OrderForm" }
}
```

The response lists each path that an error of `OrderForm` can have, beside the codes it can carry:

```json
"Lines": { "type": "array", "minItems": 1, "items": { "enum": ["InvalidFormat", "MissingRequired"] } }
```

- It describes the codes, which `Trulic.AspNetCore` returns by default. Without the package, return `ToErrorMap(error => error.Code)`.
- A path through a list or a map is a pattern, such as `^Lines\[[0-9]+\]\.Count$`. A type that leads back to itself has one pattern for every path below that place.
- A generic type has no response of its own. Its errors are part of each type that uses it.
- A failed build writes no `openapi.json`, because it can lack a module.

[ADR-0110](adr/0110-parse-errors-in-openapi.md) gives the reasons.

#### Related

- §15.1 covers the cross-aggregate-facts half of the boundary story; together the two sections form the complete boundary specification.

### 15.4 Governed Creation, Atomic Updates, and Restoration

Trulic enforces domain invariants in generated C# types even when host analyzers are disabled or the host sits in the same assembly.

#### Checked records without transitions: `Create` and `With`

A shape or entity with `check` invariants and no `transitions` block has private constructors, get-only properties, and no C# `with` copy constructor. Hosts create instances through `Create(...)` and apply multi-field updates atomically through `With(...)` using `FieldUpdate<T>`:

```csharp
var created = DateRange.Create(start: 1, end: 5);
if (created.IsOk)
{
    // Both fields update and re-validate atomically
    var moved = created.Value.With(start: 10, end: 20);
    // Omitted fields keep their current values
    var extended = created.Value.With(end: 8);
}
```

#### Governed records, read models, and standalone unions

A type with a `transitions` block emits with private constructors and no C# `with` copy constructor:

- Creation factories (`Create(...)`), `T.Parse(raw)`, `input.Parse()`, and default `JsonSerializer.Deserialize<T>(json)` accept only the declared `init` state and enforce creation rules recursively across nested values.
- Passing an already-valid child domain instance to `Create(...)` keeps that valid child without re-creating it.
- A governed type without `init` exposes no public creation factory; creation boundaries reject with `CreationNotAllowed`, and non-initial states reject with `InvalidInitialState`.
- All state and field changes flow through `<Type>Transitions.<Action>(...)` (including `=> unchanged` arrows for field updates that keep the state).

#### Restoring persisted values with `DomainRestorer`

Repositories and event-store loaders often read historical values that already sit in non-initial states (for example, `Paid` or `Shipped`). Obtain a `DomainRestorer` explicitly in your persistence layer:

```csharp
var restorer = new DomainRestorer();

// Restore from a dictionary / raw boundary graph (still enforces types, aliases, and record checks)
ParseResult<Order> restored = restorer.Restore<Order>(row);

// Restore from JSON using dedicated options (concurrent-safe, zero ambient state)
JsonSerializerOptions restoreJson = restorer.CreateJsonOptions();
Order? loaded = JsonSerializer.Deserialize<Order>(storedJson, restoreJson);
```

Notice the intentional difference between creation and restoration on JSON round-trips:

- `JsonSerializer.Deserialize<Order>(json)` uses default options and enforces **creation** rules (`init` state required).
- `JsonSerializer.Deserialize<Order>(json, restorer.CreateJsonOptions())` restores persisted values in any valid state while still enforcing structural, type, alias, and record invariants.
- `JsonSerializer.Deserialize<Input<Order>>(json, restoreJson)` still enforces **creation** rules when you call `input.Parse()`, because `Input<T>` represents untrusted new input.

#### Map rows with EF Core

EF Core sets the properties of the classes that it maps, and a generated type does not allow that. Map a class of the host, and make the domain value from it:

```csharp
public sealed class OrderRow
{
    private static readonly DomainRestorer Restorer = new();

    public required Guid Id { get; init; }
    public required decimal Total { get; init; }
    public string Status { get; private set; } = "";   // a jsonb column: {"$type":"Paid"}
    public uint Version { get; private set; }          // IsRowVersion() in the model

    public void Update(Order order) => Status = JsonSerializer.Serialize(order.Status);

    public ParseResult<Order> Restore()
    {
        using var status = JsonDocument.Parse(Status);
        return Restorer.Restore<Order>(new Dictionary<string, object?>
        {
            ["Id"] = Id,
            ["Total"] = Total,
            ["Status"] = status.RootElement,
        });
    }
}
```

The keys are the names of the JSON form, so `"boundary": { "casing": "camel" }` changes them to `id` and `total`. The rules cannot know three things about a row, so the host is responsible for them:

- **Origin.** A restorer accepts a paid order without a payment. Give it only the rows that your application wrote. A request goes through creation (§15.3).
- **Concurrency.** Two requests can decide on the same row. With a row version, the second write fails, and the host runs the decision again on the new state.
- **Age.** A row can be older than a rule. When it names a removed case or fails a new check, the result has the path and the code, and no value. Keep the row as it is and correct it with a migration. Do not start it again at the first state.

The [subscription billing sample](../samples/subscription-billing/Billing.Api/Data/Rows.cs) has the complete mapping, with tests on PostgreSQL.

#### Read messages

A message can hold a request or a copy of a saved value, and the payload looks the same. The contract of the queue selects the reader, never a field of the message. The [message consumer sample](../samples/message-consumer/README.md) runs both readers on one payload. It also shows what the host checks: the sender, the revision and a failed read.

#### Migration checklist

- Replace `new CheckedRecord(...)` with `CheckedRecord.Create(...)` (or `Parse`).
- Replace C# `record with { ... }` on checked records with `record.With(...)`, and on governed records with `<Type>Transitions.<Action>(...)`.
- Replace `T.Parse(storedRow)` or default `JsonSerializer.Deserialize<T>(storedJson)` in repositories that load non-initial states with `restorer.Restore<T>(storedRow)` or `JsonSerializer.Deserialize<T>(storedJson, restorer.CreateJsonOptions())`.
- Remove any production references to `example` fixtures (`TRULIC2199`); examples remain available only in `verify`, `forall`, other examples, the editor, living documentation, and [C# test projects](#157-use-examples-in-c-tests).

### 15.5 Standalone Domain Library Layout

When multiple applications — such as an API and a background worker — share one domain model, keep the `.trulic` modules in a **standalone domain library** `.csproj` and reference it from each host through `<ProjectReference>` ([ADR-0058](adr/0058-standalone-domain-library-boundary.md)):

```text
src/
  Orders.Domain/          # trulic.json ("layout": "library", default) + *.trulic
  Orders.Api/             # <ProjectReference Include="../Orders.Domain/Orders.Domain.csproj" />
  Orders.Worker/          # <ProjectReference Include="../Orders.Domain/Orders.Domain.csproj" />
```

1. **Scaffold the standalone library first.** `trulic init src/Orders.Domain --name Orders.Domain` creates a `net11.0` library project referencing `Trulic.SourceGenerator` and `Trulic.Runtime`, and a default `trulic.json` (`"layout": "library"`).
2. **Keep host code outside the library.** Repositories, endpoints, workers, and test fixtures live in host projects. In `"layout": "library"`, the build accepts only generated domain code, required SDK build infrastructure, and handwritten C# files named by an `extern module ... impl "..."` clause. Any other `.cs` input — including linked or explicitly included `<Compile>` files — fails `dotnet build` (in Debug and Release, even with host analyzers disabled) with locked error `TRULIC4024` naming the file. `trulic compile` reports `TRULIC4024` only for a project folder without a `.csproj`; with one, the build owns the check ([ADR-0058](adr/0058-standalone-domain-library-boundary.md)).
3. **Keep `extern` implementation files pure and narrow.** Declared `impl` files retain all purity checks (`TRULIC3011`) and may declare only the declaring extern module's `public static partial class <ModuleLeaf>Functions` with `private static` implementations, helpers, and constant tables. Extra types, subclasses, non-private helpers, mutable static state, `using` aliases, conditional compilation (`#if`), assembly attributes, or top-level statements fail with locked error `TRULIC4025` in both `dotnet build` and `trulic compile`.
4. **Split multi-project domains with ADR-0050.** A standalone domain library can reference another standalone domain library through `"references"` in `trulic.json` and a matching `<ProjectReference>` (`TRULIC4020`); project ownership and cross-project exports (`TRULIC2195`, `TRULIC2196`) stay unchanged.
5. **Migrate an existing in-host project.** If an existing `.csproj` mixes `.trulic` files and handwritten C# in one assembly, either:
   - move the `.trulic` modules (and any declared `extern impl` files) into a dedicated library project and add a `<ProjectReference>` from the host, or
   - keep in-host generation by setting `"layout": "in-host"` in `trulic.json` (or scaffolding with `trulic init --in-host`). Public construction and restoration rules stay the same in both layouts.

### 15.6 Release a domain library as a package

An application can install a domain library from a feed. It needs `Trulic.Runtime`, and no generator, compiler or solver. Reference both packages in this way:

```xml
<PackageReference Include="Trulic.SourceGenerator" Version="<version>" PrivateAssets="all" />
<PackageReference Include="Trulic.Runtime" Version="<version>" />
```

A version number does not say which rules a package holds. Add `"json"` to `docs.formats`, then run three commands on the same files:

```sh
trulic compile
dotnet pack -c Release
trulic release bin/Release/Orders.Domain.1.2.0.nupkg
```

The last command compares the package with `docs/generated`. It writes `Orders.Domain.1.2.0.trulic-release.json` beside the package. The record holds:

- the digest of the package, of its DLL and of its XML documentation file
- the digests of the `.trulic` files and of the C# files behind `impl` clauses, those of referenced projects included, and the settings that differ from the default
- the versions of Trulic, Z3 and each dependency
- the digest of each file in the docs

There is no record when the inputs differ, when the docs folder holds a page that is not from the same build, or when the build failed:

```text
Error: the build that wrote docs/generated failed.
  1 verification claim(s) failed
  mutation gate failed
  Orders.Review.IsLarge IsLarge_the_limit_Case1: failed
Correct the build, then run `trulic compile` and `dotnet pack -c Release` again.
```

Publish the docs folder and the record with the package. A person who has the three can repeat the comparison:

```sh
trulic release Orders.Domain.1.2.0.nupkg --check --docs docs
```

The checks run on a verification build of the same files, not on the DLL in the package. Install the package from a local folder into a test application before you publish it. A failed check there does not change the record.

The `///` comments of the rules ship as an XML documentation file, so an editor shows them in the application. Set `<GenerateDocumentationFile>false</GenerateDocumentationFile>` in the project to leave the file out, or `true` to get the warnings of the C# compiler about comments too.
In a workspace, run the command once for each package. The docs of the workspace cover all of them.
[ADR-0112](adr/0112-bind-a-package-to-its-evidence.md) gives the reasons and the limits.

### 15.7 Use examples in C# tests

A test of a repository or an endpoint needs valid values. The rules already have them as [attached examples](language-reference.md#8-attached-examples). Set `TrulicExamples="true"` on the reference from the test project to the domain library, and add the generator:

```xml
<ItemGroup>
  <ProjectReference Include="../Orders.Domain/Orders.Domain.csproj" TrulicExamples="true" />
  <PackageReference Include="Trulic.SourceGenerator" Version="<version>" PrivateAssets="all" />
</ItemGroup>
```

The build of the test project then generates an internal class for each public record that has examples. `example Paid` of the entity `Order` is `OrderExamples.Paid`:

```csharp
[Fact]
public void APaidOrderShips()
{
    var shipped = OrderTransitions.Ship(OrderExamples.Paid, "box-9");

    Assert.True(shipped.IsOk);
}
```

- **An example states its value.** `OrderExamples.Paid` does not show that `Pay` can make a paid order. A row in a `verify` block shows that. The docs mark such an example with _(assumed start)_.
- **An example passes each check of its record.** An example that fails a check is the error `TRULIC2173` in the test project.
- **Only a test project gets them.** The build of another project stops at the attribute, because an application could then start with an order that nobody paid. The domain library and its package do not change.
- **The test project needs the `.trulic` files.** Use a `<ProjectReference>`. A package of the domain library has no examples.
- **An example computes without a branch.** It can call a function that has none. For an example with `match`, `? :`, a lambda or an `extern` function, the member gives an error with the reason when a test uses it. The same holds for `Some(None)`, which JSON cannot tell from `None`, and for a generic record that holds a private type.

[ADR-0113](adr/0113-examples-in-test-projects.md) gives the reasons.

### 15.8 Check a host against its rules

An API can send the correct rejection of a payment and still save the order as paid. The rules are right, so no `verify` block fails. The next payment then saves the correct state, so a test that reads only the last state passes too.

`Trulic.HostTesting` runs the same steps against the rule and your application, and compares the two after each step. Add it to a test project that uses xUnit, NUnit or MSTest:

```bash
dotnet add package Trulic.HostTesting
```

Tell the check how to reach your application. This host uses a service and a table of the application, `OrderService` and `Orders`:

```csharp
internal sealed class OrderHost(OrdersDb db, OrderService service) : IHostUnderTest<Order, Order.Command>
{
    public async Task ResetAsync(Order start)
    {
        await db.ClearAsync();
        await db.InsertAsync(start);
    }

    public async Task<HostAnswer> RunStepAsync(Order.Command step)
    {
        var decision = await service.RunAsync(step);
        return decision.Match(_ => HostAnswer.Accepted, HostAnswer.Rejected);
    }

    public async Task<HostObservation<Order>> ObserveAsync()
    {
        var row = await db.ReadOrderAsync();
        var state = new HostState<Order>()
            .Field(order => order.Id, (OrderId)row.Id)
            .Field(order => order.Total, (Money)row.Total)
            .Case(order => order.Status, row.Status)
            .NotExposed(order => order.DueAt);
        return new(state, await db.ReadEventsAsync());
    }
}
```

A host that can read a whole `Order` gives it in place of the `HostState`. Then write the steps, and include some that the rule rejects:

```csharp
[Fact]
public async Task TheHostFollowsTheRules()
{
    var report = await HostCheck.RunAsync(
        new OrderHost(db, service),
        (order, command) => OrderTransitions.Apply(order, command),
        [
            new("an underpayment, then the price", OrderExamples.New,
                [new Order.Command.Pay((Money)19.99m), new Order.Command.Pay((Money)20m), new Order.Command.Ship()]),
            new("a shipment before the payment", OrderExamples.New,
                [new Order.Command.Ship()]),
        ]);

    output.WriteLine(report.ToString());
}
```

The test fails when the host differs from the rule. The message names the first step that differs in each case:

```text
Host check of Order: 1 case agrees, 1 case differs.

DIFFERS: an underpayment, then the price
  1. Pay(19.99): rejected with InvalidPayment { Expected: 20, Received: 19.99 }. The host differs:
     Status: the rule has Draft, the host has Paid
  Not run: 2. Pay(20), 3. Ship

AGREES: a shipment before the payment
  1. Ship: rejected with NotAllowed(Draft, Ship)

Compared: Id, Total, Status (case only), events, answers, rejection details.
Not exposed: DueAt.
```

- **Read the storage.** An `ObserveAsync` that repeats the answer of the API cannot find a wrong save.
- **Name each field.** The check fails until the state has each field, or `NotExposed` accepts that no step compares it. `HostEvents.NotExposed` and `HostAnswer.NotExposed` do the same for the events and the answer. The report lists what the check compared and what it did not.
- **Start where the `transitions` block starts.** Reach a later state with steps. A case that starts at another state has no verdict.
- **No verdict is not a pass.** When the reset, a step or a read throws, the test fails and the report names the method. It does not say that the host differs.
- **A step can be a type of your test.** For a rule with `using [Moment]`, write `record At(DateTimeOffset Time, Order.Command Command)`. Pass `step.Time` to `Apply`, and set the clock of the application to it. A [fact](language-reference.md#361-declarative-state-transitions-transitions-block) works as a step too.
- **The report shows the values of the steps.** Do not use the data of a real customer. A field with a tag that `redacts` shows only that it differs.
- **The check covers the cases that you list.** It runs one step at a time, so it finds no race between two requests.

[The subscription sample](../samples/subscription-billing/Billing.Tests/HostCheckTests.cs) checks an API with PostgreSQL and finds a cancellation that is not saved. [ADR-0116](adr/0116-check-a-host-in-its-own-tests.md) gives the reasons.

---

## 16. Authoring & Refactoring

The Trulic LSP (VS Code extension, or any LSP client) ships a refactoring suite built on a workspace-wide symbol graph. Every operation is all-or-nothing: when an edit cannot be applied safely it is refused with a `TRULIC5xxx` diagnostic naming the reason — never partially applied.

### Find All References

On a [business decision](language-reference.md#226-business-decisions), use **Go to Definition** on the name or number to read the record.
Use **Find All References** on the record to see each target and citation. The Trulic References view lists them in separate groups.
The editor omits protected decisions and citations from protected records. It refuses a rename that would need a hidden reference.

References also work on types, functions, constants, fields, union variants, tags, modules, examples, and `fulfills` spec IDs. Each reference carries a usage kind (type position, value position, in pattern, in with-expression, in verify block, import, tag application). In VS Code, *Trulic: Find All References* populates the **Trulic References** view grouped by usage kind; `fulfills` IDs group every declaration that fulfills a given spec.

### Rename

Renaming rewrites the definition and every reference across all modules in the workspace, including imports, patterns, and with-expressions. Renaming a module also renames its `.trulic` file (when the file follows the last-segment naming convention and the client supports file operations). Applied renames append to `.trulic/renames.json` (see `docs/spec/rename-manifest.schema.json`) so external tooling can follow.

**Rename** on a decision changes the definition, every target and each citation in the project, even in a module without an import.
A module rename updates the qualifiers in these references and keeps any prefix that comes from folders.
Fix syntax errors in the project before you rename a module. A number can replace a name only for one target with no qualified references.
Rename and extraction refuse a name that an unresolved decision reference already uses.

Rename refuses, with the offending name and location:

| Refusal | Code |
|---|---|
| Built-in types and intrinsics | `TRULIC5001` |
| Symbols defined outside the workspace root (stdlib, vendored libraries) | `TRULIC5002` |
| `fulfills` spec IDs (owned by external systems) | `TRULIC5003` |
| The new name collides with a visible declaration, or with a name that a transition binds or reads, for that transition's parameter. A name in a module would mean something else after the rename, such as a constant that a field then hides | `TRULIC5004` |
| The new name violates Trulic naming conventions | `TRULIC5005` |
| The symbol has more than one declaration with the same name (duplicate declarations, or same-named bindings in sibling scopes), or is a union transition's parameter that a decorating clause reads for several overloads | `TRULIC5010` |

### Move

Moving a top-level declaration to another module cuts its full span (doc comments, tags, nested examples and verifies) and inserts it into the target, adjusting imports everywhere: the target gains imports for the declaration's dependencies, the source gains an import if it still uses the declaration, consumers' selective imports split between old and new homes, and emptied imports are stripped. Moves refuse when the target is an extern module (`TRULIC5007`) or when the move would create an import cycle (`TRULIC5006`, naming the cycle).

Comments travel by one rule. The declaration takes its doc comment, the comments on their own lines directly above it (no blank line between), and the comments after it on its last line. A comment that a blank line separates from the declaration stays where it is. A move never drops a comment: when an import it would remove holds a comment, or an import it would rewrite holds a comment inside its braces, the move refuses with `TRULIC5011`.

### Review a business decision

Save your changes. In a trusted local project, run **Trulic: Review Decision Target** from the Command Palette.
Choose one target and enter your name. The preview shows the current rule, or the approved example beside the current one and its result.
Check the answer before you approve. Press Escape to cancel.
A sample requires **Approve Sampled Evidence**. A failed example cannot receive approval.

For example, the contract includes day 14. The rule changes from `days <= 14` to `days < 14`.
The example changes from `(14) == true` to `(14) == false`.
Both now agree, but the decision log says **Approval lost** and still shows `(14) == true` as the approved case.
Compare the targets with `trulic decisions show Orders.Window`. Correct the rule and example or ask the owner to change the answer.
Review each target separately. Commit the review file beside the decision definition.

Use **Trulic: Acknowledge Decision Change** to acknowledge a removal, detachment or reopening. Give a reason and confirm.
See [Record a review](language-reference.md#record-a-review) for the equivalent CLI commands.

### Extract

- **Extract to decision record** - Put the cursor in one inline question. Accept the next number above all numbers in this module or type a name such as `RefundWindow`. The editor replaces only that question and appends the record to the module. Press Escape to cancel.
- **Extract type alias** — on a function `check` clause constraining a single parameter: the check becomes a named `type` alias, with each read of the parameter rewritten to `value`, and the parameter is retyped. Every other check in the module that reads the same once its parameter is written `value` is replaced the same way, and each parameter is retyped once. A check that reads its parameter where it binds `value` itself is refused (`TRULIC5009`), since the read would name that binding in the alias; such a check is never a match either. The comments in the selected clause, before it on its first line and after it on its last line go to the alias. An identical clause that holds a comment stays as written.
- **Extract function** — on a selected expression: free variables become typed parameters and the new function's kind follows the selection's capability footprint (`contextual` carrying the capability when the selection touches one, `pure` otherwise).

### Convert `if`-reject to a precondition `check`

An imperative guard at the top of a function body —

```trulic ignore
pure AddItem(order: Order, item: LineItem): Order
  rejects ItemLimitError
{
  if (order.Items.Length >= 10) {
    reject ItemLimitError.TooManyItems { Count: order.Items.Length + 1, Limit: 10 }
  }
  return order with { Items: order.Items.add(item) }
}
```

— says the same thing as a declarative `check` precondition, but hides it from the generated docs, from structured error-data inference, and from proof lowering. The analyzer flags such guards (`TRULIC6001`/`TRULIC6002`, advisory `note` severity) and suggests the rewrite:

```trulic ignore
pure AddItem(order: Order, item: LineItem): Order
  rejects ItemLimitError
  check order.Items.Length < 10 rejects ItemLimitError.TooManyItems { Count: order.Items.Length + 1, Limit: 10 }
{
  return order with { Items: order.Items.add(item) }
}
```

The fix negates the guard condition (`>= 10` → `< 10`) and converts stacked guards in source order. The function must declare a `rejects` clause. A movable predicate cannot emit or propagate a rejection. The fix inlines a leading `let` only when the guard is its sole consumer and the initializer is safe to delay or repeat. Compound conditions (`a && b`, `TRULIC6003`) and `if`/`else if` reject chains (`TRULIC6004`) receive advice for manual conversion.
Analysis withholds a conversion and its advice when the guard or its leading
`let` bindings contain an error or a [decision marker](language-reference.md#226-business-decisions).
It also withholds both when the rejection cannot move to the check. When a guard raises a leading `let` binding, the check's rejection
channel must carry each result of the initializer.

Apply it from the editor with the **Convert to precondition check** quick-fix, or across a tree with `compile fix` (in place by default, or `--check` to list what would change). Either path reprints the file canonically. Setting `TRULIC6001` or `TRULIC6002` to `none` in the `diagnostics` section of `trulic.json` hides the note. Both conversions remain available.

---

## Next Steps

- [Language Reference](language-reference.md) — full syntax and type system specification
- [Design Philosophy](design-philosophy.md) — core principles and design decisions
- [Architecture & Tooling](architecture.md) — compiler pipeline and host integration
