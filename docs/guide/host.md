# Host: how does C# call a rule?

`trulic init src/Shop.Domain --name Shop.Domain` creates a library for the rules. The
application references it with a `<ProjectReference>`, and `dotnet build` generates the
C#. With this module:

```trulic emit
module Shop.Billing

type Money: Decimal
    check value >= 0.0 rejects Negative("an amount is zero or more")

    verify "zero is money" {
        (0.00) == 0.00
        (-0.01) rejects Money.Negative
    }

error BillingError {
    Late(DueAt: Instant)
}

/// Accepts a payment up to and including the due time.
contextual Settle(amount: Money, dueAt: Instant): Money
    rejects BillingError
    using [Moment]
{
    if (Moment > dueAt) {
        reject BillingError.Late(dueAt)
    }
    return amount

    verify "the due time is in time" {
        (9.00, "2026-03-01T12:00:00Z", Moment: "2026-03-01T12:00:00Z") == 9.00
        (9.00, "2026-03-01T12:00:00Z", Moment: "2026-03-01T12:00:01Z") rejects BillingError.Late
    }
}
```

the application writes:

```csharp
using Shop.Billing;
using Trulic.Runtime;

public static class Payments
{
    public static string Pay(decimal raw, DateTimeOffset dueAt, TimeProvider clock)
    {
        // Input from outside: Parse returns each error and does not throw.
        ParseResult<Money> amount = Money.Parse(raw);
        if (!amount.IsSuccess)
            return string.Join("; ", amount.Errors);

        // A rule that can refuse returns a Result. The time is a parameter.
        Result<Money, BillingError> paid =
            BillingFunctions.Settle(amount.Value, dueAt, clock.GetUtcNow());
        return paid.Match(
            ok: money => $"paid {money.Value}",
            error: reason => reason is BillingError.Variants.Late late
                ? $"due at {late.DueAt:O}"
                : reason.ToString());
    }
}
```

| In Trulic | In C# |
|---|---|
| `module Shop.Billing` | the namespace `Shop.Billing` and the class `BillingFunctions` |
| a function | a static method. With `rejects`, it returns `Result<T, E>` |
| a type with a check | `Money.Parse(raw)`, `Money.Create(value)`, or the cast `(Money)value`, which throws |
| a case with content | a record under `Variants`, such as `BillingError.Variants.Late` |
| a `shape` | `new Offer(9.00m, until)`. With a `check`, `Offer.Create(…)` returns a `Result` |
| an `entity` with `transitions` | `Order.Create(Id: …, Total: …)`, which starts it in the `init` state |
| `transitions` on `Order` | the class `OrderTransitions` with a method for each command |
| `Integer`, `Rational`, `Instant` | `long`, `Trulic.Runtime.Rational`, `DateTimeOffset` |
| `List<T>`, `Option<T>` | `TrulicList<T>` from `TrulicList.From(items)`, `Option<T>` from `Option.Some(value)` |

For an upgrade from 0.4, use `trulic migrate --from 0.4 --to 0.5` in the project.
Add `--host ../Host` for a separate C# folder. Review each conversion into an alias.
The CLI can rename a JSON converter for a union with type cases. Only a repeat
with `--apply` and the preview token changes files. Build and verify separately.

## What the application keeps

- **Input.** Parse it at the boundary. In ASP.NET Core, add the package
  `Trulic.AspNetCore` and take a `Parsed<Money>` in the endpoint.
- **Facts and time.** Read the clock and the database, and pass the values in.
- **Refusals.** Choose the response, the message or the retry for each one.
- **Storage.** Load the state, call the rule and save the result. `Order.Parse` is for
  input, so it accepts the `init` state only. For a saved order, use
  `JsonSerializer.Deserialize<Order>(json, new DomainRestorer().CreateJsonOptions())`.
- **CI.** Run `trulic compile`. `dotnet build` runs no example.

Keep the tests of a rule in its `verify` block, where the build checks that they notice
a change. Test the code around the rule in C#. The package `Trulic.HostTesting` runs the
same commands against the rule and the application, and names the first command after
which the answer, the saved state or the events differ.

## Which rule can the application call?

For one rule, run `trulic show Commerce.Orders.Order.Pay --callers`.
Add the same application options as for `map`. Use `--review` for the
authored examples, decisions and results from a current JSON guide.
Neither command runs the application or the examples.

In the domain project, use `trulic map --app Shop.dll --assembly Domain.dll` with
the paths to the built application and its Release domain library. Repeat
`--assembly` for each helper library. Use `--entry Payments.Pay` to add an entry
point. A test has its own path with `--test Tests.dll --test-entry Cases.Pay`.

A path shows a possible call. A library without its consumer can have callers
outside the search. An unresolved call or a different rule revision can leave the
answer unknown. Add `--json` for the assembly digests and rule targets.
