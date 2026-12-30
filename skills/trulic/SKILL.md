---
name: trulic
description: Write, verify and call business rules in Trulic. Use when you create or change a .trulic module, read `trulic compile` output or a TRULIC diagnostic, judge what the examples, proofs and samples of a rule establish, or call the generated C# from a .NET application.
license: MIT
metadata:
  trulic-version: "0.0.0"
---

# Trulic

Trulic holds the business-rule core of a .NET application: what is valid, which
transitions are allowed, and how a decision follows from its inputs. A `.trulic`
module compiles to C# through a source generator. The `verify` blocks at the end
of each function hold the examples and claims of the rule. `trulic compile` runs
them and renders the documentation into `docs/generated`. The application keeps
I/O, persistence, the clock and orchestration.

## Start from the installed toolchain

This skill describes the Trulic release in `metadata.trulic-version`. Compare it
with the CLI of the project, in the folder that holds `.config/dotnet-tools.json`:

```bash
dotnet trulic --version
```

When the two differ, tell the author, and let the toolchain win: a diagnostic
and its `help:` line describe the installed compiler. For the language reference
that matches the installed release, follow the link from `dotnet trulic guide`.

For the syntax, run `dotnet trulic guide`. It prints short topics for the installed
version, without a network. Read `dotnet trulic guide traps` before you write your
first module.

## From a rule to a verified module

1. **Find the rule and its reason.** Read the `rationale` block, the `///`
   comments, each `because`, and the sibling modules. For each significant
   threshold, rate or exception, find why it holds. Ask the author when no text
   says why, and record the answer in the `rationale` or a `because`. Until the
   author answers, keep the question open in your reply.
2. **Model the data, then the decision.** A value with a rule is a constrained
   alias (`type Money: Rational check … rejects …`). A closed set of cases is a
   `union`, a record compared by its fields a `shape`, a record compared by
   identity an `entity`, and the rejections an `error`. A precondition is a
   `check … rejects … because "…"` clause on the function. A decision over one
   or more inputs is a `match`. A rule that reads the clock is
   `contextual … using [Moment]`.
3. **Take each expected value from the rule.** Work it out from the rationale or
   from the answer of the author before you run the code. A row copied from the
   result agrees with the code by construction, so it cannot show that the code
   is wrong.
4. **Choose rows that tell plausible policies apart.** At a threshold, write one
   row on each side: `49.99` and `50.00` separate `>=` from `>`. At a rounding
   step, choose an input where the modes disagree, such as an amount with an odd
   last cent. Where two readings of the rule give different results, a row at
   that input is the question for the author.
5. **Run `dotnet trulic check` during edits, and `dotnet trulic compile` to finish.**
   `dotnet trulic check` runs parse/semantic checks (`--errors-only`) and only
   the `verify` examples affected by your edit or matching a named declaration,
   without modifying files or docs. `dotnet trulic compile` is the full build
   and gate: it runs every row and claim, checks the verification obligations,
   runs mutation analysis and writes the docs. `dotnet build` only generates
   code. `dotnet trulic compile fix` applies the automatic fixes and formats
   each file.
6. **When a row fails, find the wrong side.** Correct a wrong expectation from
   the rule, and a wrong body in the body. Change an expectation only for a
   reason from the rule. When the rule does not decide, ask.

## When the code and its prose disagree

A `rationale`, a `///` comment or a `because` can state one policy while the
body computes another. Neither side wins by default. Report it this way:

1. Cite the sentence and the expression, each with its file and line, and the
   row that shows the difference. When no row shows it, say so.
2. Propose a row at an input where the two policies give different results. Give
   both expected values, each with the policy it follows.
3. Ask the author which policy they intend. Leave the expected value as `___`
   until they answer. The build refuses a blank (`TRULIC2002`), so an open
   question cannot pass as evidence.

## A complete module

```trulic emit
module Shop.Shipping

rationale {
    Baskets of 50.00 or more ship free, because the margin on a basket of
    that size covers the carrier fee. Smaller baskets pay a flat 4.90.
    An empty basket is not an order.
}

type Money: Rational
    check value >= 0.0 rejects ShippingError.NegativeAmount
    verify "money is never negative" {
        (-0.01) rejects ShippingError.NegativeAmount
        (0.00) == 0.00
    }

error ShippingError {
    NegativeAmount
    EmptyBasket
}

const FreeShippingFrom: Money = 50.00

/// The shipping fee for a basket.
pure ShippingFee(subtotal: Money, items: Integer): Money
    rejects ShippingError.EmptyBasket
    check items > 0 rejects ShippingError.EmptyBasket
        because "An empty basket is not an order"
{
    return subtotal >= FreeShippingFrom ? 0.00 : 4.90

    verify "the threshold, pinned on both sides" {
        (49.99, 1) == 4.90
        (50.00, 1) == 0.00
        (50.00, 0) rejects ShippingError.EmptyBasket
    }
    verify "the fee never exceeds the flat rate" forall (subtotal, items) where items > 0 {
        (subtotal, items) <= 4.90
    }
}

/// Whether a parcel missed its promised delivery at the supplied instant.
contextual IsLate(promisedBy: Instant): Boolean
    using [Moment]
{
    return Moment > promisedBy

    verify "judged against the supplied clock" {
        ("2026-03-01T12:00:00Z", Moment: "2026-03-01T12:00:01Z") == true
        ("2026-03-01T12:00:00Z", Moment: "2026-03-01T12:00:00Z") == false
    }
}
```

- The rows at `49.99` and `50.00` pin the threshold on both sides, and the
  `rejects` row covers the precondition.
- The `forall` claim states a bound for every subtotal. The build proves it, and
  the page shows `[proven]`.
- `Money` verifies its own check. A function row whose input fails an alias
  check never runs the function, so test each check on its alias.
- `IsLate` never reads the clock. Each row supplies `Moment`, and the host
  supplies it in production.

## Read what the build reports

| Code | What it means | What to do |
|------|---------------|------------|
| `TRULIC3005` | No row reaches an outcome, such as a branch or the false side of a check. `compile fix` adds the row with `___` | State the expected value from the rule |
| `TRULIC3017` | A mutation variant survives: no row tells it apart from the code. The message can name an input that tells them apart | Add a row at that input, and take its expected value from the rule, not from the result of the code. When the rule does not decide, leave `___` and ask the author |
| `TRULIC2002` on `___` | A draft left a blank for a value | State the value the rule requires, or keep the question open |
| `TRULIC2173` | A literal fails its alias check | Test the check in the verify block of the alias |
| `TRULIC2222` | An entity compares by identity, so the expected value does not check the field it names | Write `is { Field: value }` |

A passing build can still leave a rule unchecked. **Weakest evidence** in
`docs/generated/README.md` names the rules that the build checked least, each
with the next step. Do the step, or tell the author what stays open.

Then read `docs/generated/<Module>.md`. Each page starts with the build verdict
and the evidence in this build. For each function it shows the rule source and
each row with its result. Cite the page and the row when you tell the author
what the rule does.

## Name the evidence for each claim

| Kind | Where it shows | What it establishes |
|------|----------------|---------------------|
| Example | A `verify` row, `[verified]` | The rule gives this result for these inputs |
| Proof | A `forall` claim, `[proven]` | The claim holds for every input in its scope, and no defect is reachable |
| Sample | A `forall` claim, `[sampled(N)]` | No counter-example among N sampled inputs. It is not a proof |
| Assumption | A `where` filter, a `check` precondition, a `Moment` a row supplies, an extern `because` | What the other kinds take as given. The author or the host must make it true |

The **Trust** section of the page lists what the claims of the module rest on,
such as an extern, a refused or sampled claim, or a default capability.

When you report what a rule does, name the kind: "the row at 50.00 shows free
shipping", "proven for every subtotal when the basket has an item", "assumes
that the host supplies the current instant". A `failed`, `unverified` or
`refused` claim establishes nothing, and a surviving mutation variant shows a
behaviour that no row pins.

## Call it from .NET

`trulic init src/Shop.Domain --name Shop.Domain` creates a domain library: a
`.csproj` that references `Trulic.SourceGenerator`, a `trulic.json`, a tool
manifest for the CLI and a starter module under `domain/`. Each application
references the library with a `<ProjectReference>`. With the module above:

```csharp
using Shop.Shipping;
using Trulic.Runtime;

// Untrusted input: Parse collects every error and never throws.
ParseResult<Money> subtotal = Money.Parse(49.99m);
if (!subtotal.IsSuccess)
{
    Console.WriteLine(string.Join("; ", subtotal.Errors));
    return;
}

// A function with `rejects` returns Result<T, E>. The host decides what each rejection means.
Result<Money, ShippingError> fee = subtotal.Value.ShippingFee(1);
Console.WriteLine(fee.Match(
    ok: f => $"fee {f.Value.ToDecimalExact()}",
    error: e => e is ShippingError.Variants.EmptyBasket ? "empty basket" : $"rejected: {e}"));

// A capability is a parameter. The host supplies the instant.
Console.WriteLine(ShippingFunctions.IsLate(DateTimeOffset.Parse("2026-03-01T12:00:00Z"), DateTimeOffset.UtcNow));
```

Module `Shop.Shipping` generates namespace `Shop.Shipping` and the class
`ShippingFunctions`. A function whose first parameter is a declared type is also
an extension method on it. `Integer` becomes `long`, `Rational` becomes
`Trulic.Runtime.Rational`, `Instant` becomes `DateTimeOffset`, and each variant
of a union or an error has a record under `.Variants`.

The host keeps these jobs:

- **Parse input at the boundary.** `T.Parse(raw)` returns every error with its
  path and code. `Money.Create(amount)` returns the rejection as a value. The
  cast `(Money)amount` from the base type throws on an invalid value. In
  ASP.NET Core, add the package `Trulic.AspNetCore`: an endpoint takes
  `Parsed<Money>`, and MVC takes `Money` after `AddControllers().AddTrulic()`.
- **Supply each capability.** Pass one `DateTimeOffset` from one clock for
  `Moment`.
- **Map each rejection.** The rejection is data: choose the response, the retry
  or the message.
- **Gather facts from outside.** Uniqueness, permissions and stored state reach
  the rule as inputs. I/O, persistence and orchestration stay in the host.
- **Gate CI on `dotnet trulic compile`.** Keep each domain claim as a `verify`
  row, where mutation analysis can read it, and keep host tests for the
  adapters. A test project with `TrulicExamples="true"` on its reference to the
  domain library gets each `example` as a value, such as `OrderExamples.Paid`.
- **Check what the host saves.** The package `Trulic.HostTesting` runs the same
  commands against `OrderTransitions.Apply` and the host, and fails at the first
  step where the answer, the saved state or the events differ. Implement
  `IHostUnderTest`, read from the storage, and include commands that the rule
  rejects.

## Further reading

- Language reference: https://github.com/trulic/trulic/blob/main/docs/language-reference.md
- Usage guide: https://github.com/trulic/trulic/blob/main/docs/guide/README.md
- Getting started, including the host setup:
  https://github.com/trulic/trulic/blob/main/docs/guide/getting-started/README.md
- Diagnostic codes: https://github.com/trulic/trulic/blob/main/docs/diagnostic-codes.md
