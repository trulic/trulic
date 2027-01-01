# Trulic

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/brand/logo-dark.svg">
  <img src="logo.svg" alt="Trulic logo" width="96" align="left">
</picture>

Trulic (from Truth + Logic) is a small language for the rules at the core of a business application: what is valid, which state transitions are allowed, and how decisions follow from inputs. You write `.trulic` modules. The toolchain compiles them to C# through a .NET source generator, runs the verifications written beside each function, and renders documentation from the same model. The host application keeps I/O, persistence, and orchestration.

The guide shows formulas and examples by default. [Choose source access and protect sensitive rules](docs/language-reference.md#96-generated-documentation-governance-406) before you share it.

See [trulic.io](https://trulic.io) for a guided example and the living documentation that Trulic generates.

> [!IMPORTANT]
> Trulic 0.x is an early preview. The generated C# ABI, the `Trulic.Runtime` ABI, the `trulic.json` schema, and `.trulic` source compatibility may change between 0.x releases without a migration path. [Preview an upgrade from 0.4 to 0.5](docs/guide/tooling/README.md#upgrade-from-04-to-05) before you change the application.

## Example

On `main`, this example follows the development version of Trulic. If you installed the stable CLI from NuGet, [download the matching order example](https://trulic.io/examples/Orders.trulic).

One module, three kinds of logic: a state machine on an entity, a pure function, and a contextual function that reads the clock as a declared capability.

```trulic emit
module Commerce.Orders

rationale {
  An order's amount due is its total less a discount, and an unpaid draft
  is overdue once the supplied clock passes its due date.
}

type Money: Rational
  check value >= 0.0 rejects OrderError.InvalidMoney
  verify "zero is money" {
    (-0.01) rejects OrderError.InvalidMoney
    (0.00) == 0.00
  }

type Rate: Decimal
  check value >= 0.0 && value <= 1.0 rejects OrderError.InvalidRate
  verify "a rate is a share of the whole" {
    (-0.01) rejects OrderError.InvalidRate
    (1.01) rejects OrderError.InvalidRate
    (1.00) == 1.00
  }

union OrderStatus {
  Draft
  Paid
  Shipped
  Cancelled(Reason: String)
}

error OrderError {
  InvalidMoney
  InvalidRate
  InvalidPayment(Expected: Money, Received: Money)
}

entity Order {
  Id: Uuid
  Total: Money
  DueAt: Instant
  Status: OrderStatus

  transitions on Status {
    init Draft

    Pay(amount: Money): Draft => Paid
      check amount == Total rejects OrderError.InvalidPayment { Expected: Total, Received: amount }

    Ship: Paid => Shipped
    Cancel(reason: String): [Draft, Paid] => Cancelled(reason)

    never ever Shipped => Draft because "A shipped order cannot return to draft"

    verify "lifecycle" {
      Pay(Order.Draft, 20.00) is { Status: OrderStatus.Paid }
      Pay(Order.Draft, 19.99) rejects OrderError.InvalidPayment
      then Pay(20.00) is { Status: OrderStatus.Paid }
      and IsOverdue(Moment: "2026-03-02T00:00:00Z") == false
      and AmountDue(0.10) == 18.00
      then Ship() is { Status: OrderStatus.Shipped }
      Ship(Order.Draft) rejects NotAllowed
      Cancel(Order.Draft, "customer request") is {
        Status: OrderStatus.Cancelled { Reason: "customer request" }
      }
    }
  }

  example Draft {
    Id: "11111111-1111-1111-1111-111111111111"
    Total: 20.00
    DueAt: "2026-03-01T00:00:00Z"
    Status: OrderStatus.Draft
  }
}

pure AmountDue(order: Order, discount: Rate): Money {
  return order.Total * (1.0 - discount)

  verify "discount applies to the total" {
    (Order.Draft, 0.10) == 18.00
    (Order.Draft, 0.00) == 20.00
  }
  verify "no discount leaves the total unchanged" forall (order) {
    (order, 0.0) == order.Total
  }
}

contextual IsOverdue(order: Order): Boolean
  using [Moment]
{
  return order.Status == OrderStatus.Draft && Moment > order.DueAt

  verify "overdue is judged against the supplied clock" {
    (Order.Draft, Moment: "2026-03-02T00:00:00Z") == true
    (Order.Draft, Moment: "2026-03-01T00:00:00Z") == false
    (Order.Draft, Moment: "2026-02-01T00:00:00Z") == false
    (Order.Draft with { Status: OrderStatus.Paid }, Moment: "2026-03-02T00:00:00Z") == false
  }
}
```

`trulic compile` runs the examples, checks the claims and [explores extra inputs](docs/language-reference.md#6101-explore-extra-inputs).
A confirmed overflow fails the build even outside a claim’s filter. The build fails when a public function lacks the evidence its contract requires.
Only the `transitions` block can change `Status`. The `never ever` claim checks every route through the graph.
The host supplies `Moment` to `IsOverdue`. Each example supplies its own time.

Should `Pay` accept 20.01 on a draft for 20.00? The [generated questions](docs/language-reference.md#generated-questions) show that this rule rejects it.
Ask the policy owner what should happen. [Record the decision and review the example](docs/guide/language/decisions.md).

The two `AmountDue` examples check individual calls. Its `forall` claim proves that a zero discount preserves the total for every valid order.
When the proof tier refuses a claim, the sampler can try individual inputs.
The [usage guide](docs/guide/modeling.md#7a-beyond-verify-verify--forall) explains what that evidence establishes.

The module is [`examples/Orders.trulic`](examples/Orders.trulic), quoted here verbatim, and `ReadmeExampleTests` holds the two equal. The documentation Trulic renders from it is [`docs/generated/Commerce.Orders.md`](docs/generated/Commerce.Orders.md), state diagram included. The same test compiles and runs the host program below and compares its output with the lines quoted under it.

### From the host

The shell constructs values, calls transitions and functions, and decides what a rejection means. The clock is a parameter, so the domain never reads it:

```csharp
using Commerce.Orders;
using Trulic.Runtime;

var order = Order.Create(
    Id: Guid.NewGuid(),
    Total: Money.Create(Rational.FromDecimal(20.00m)).Value,
    DueAt: new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero));

// A transition returns Result<Order, TransitionRejection<OrderStatus, OrderError>>: NotAllowed
// when the state has no arrow for it, or Rejected with an OrderError. The shell decides what
// a rejection means.
var paid = OrderTransitions.Pay(order, Money.Create(Rational.FromDecimal(19.99m)).Value);
Console.WriteLine(paid.Match(
    ok: o => $"paid, status {o.Status}",
    error: e => e.RejectedError is OrderError.Variants.InvalidPayment p
        ? $"rejected: expected {p.Expected}, received {p.Received}"
        : $"rejected: {e}"));
Console.WriteLine(OrderTransitions.Ship(order).Match(ok: o => "shipped", error: e => $"refused: {e}"));

// Pure functions are extension methods over the generated types.
Console.WriteLine(order.AmountDue((Rate)0.10m));

// A contextual function takes its capability as a parameter. The shell chooses the
// instant; in production that is the real clock.
var now = new DateTimeOffset(2026, 3, 2, 0, 0, 0, TimeSpan.Zero);
Console.WriteLine(order.IsOverdue(now));
```

```
rejected: expected 20, received 1999/100
refused: NotAllowed(Draft, Ship)
18
True
```

<details>
<summary>The generated C# behind those calls</summary>

`dotnet build` runs the source generator and emits one C# file per declaration into your project. Abridged, the surface for the module above is:

```csharp
public readonly record struct Money                     // reads as a Rational; each construction but default runs the check
{
    public Money(Rational Value);                       // throws for a failed check, as the cast (Money)value does
    public static Result<Money, OrderError> Create(Rational value);
}

public readonly record struct Rate                      // the same shape as Money
{
    public Rate(decimal Value);
    public static Result<Rate, OrderError> Create(decimal value);
}

public closed record OrderStatus                         // one sealed record per variant under Variants
{
    public static readonly OrderStatus Draft;
    public static readonly OrderStatus Paid;
    public static readonly OrderStatus Shipped;
    public static OrderStatus Cancelled(string reason);
}

public closed record OrderError                          // exactly the members the module declares
{
    public static readonly OrderError InvalidMoney;
    public static readonly OrderError InvalidRate;
    public static OrderError InvalidPayment(Money expected, Money received);
}

public sealed class Order                                // private ctor; created only through init Draft or DomainRestorer
{
    public Guid Id { get; }
    public Money Total { get; }
    public DateTimeOffset DueAt { get; }
    public OrderStatus Status { get; }
    public static Order Create(Guid Id, Money Total, DateTimeOffset DueAt);
    public static ParseResult<Order> Parse(object? input);
}

public static class OrderTransitions                     // the block's channel: NotAllowed or Rejected(OrderError)
{
    public static Result<Order, TransitionRejection<OrderStatus, OrderError>> Pay(Order self, Money amount);
    public static Result<Order, TransitionRejection<OrderStatus, OrderError>> Ship(Order self);
    public static Result<Order, TransitionRejection<OrderStatus, OrderError>> Cancel(Order self, string reason);
    public static bool IsTerminal(Order self);           // Shipped or Cancelled
}

public static class OrdersFunctions
{
    public static Money AmountDue(this Order order, Rate discount);
    public static bool IsOverdue(this Order order, DateTimeOffset moment);
}
```

The generated `Pay` entry checks the state and amount before it calls the transition body. Both methods appear below as emitted.

```csharp
public static global::Trulic.Runtime.Result<Order, global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>> Pay(Order self, Money amount)
{
    global::Commerce.Orders.Order.__Verify(self);
    global::Commerce.Orders.Money.__Verify(amount);
    return Pay__Body(self, amount);
}

private static global::Trulic.Runtime.Result<Order, global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>> Pay__Body(Order self, Money amount)
{
    global::Trulic.Runtime.Internal.Verification.VerificationContext.TransitionBegins();
    long __call = global::Trulic.Runtime.Internal.Verification.VerificationContext.IsActive ? global::Trulic.Runtime.Internal.Verification.VerificationContext.EnterCall("Commerce.Orders.Order.Pay", 0, new object?[] { self, amount }) : -1;
    long __line = 0;
    try
    {
        global::Trulic.Runtime.Result<Order, global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>> __result = __Run();
        return global::Trulic.Runtime.Internal.Verification.VerificationContext.Exited<Order, global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>>(__call, 0, __line, __result);
        global::Trulic.Runtime.Result<Order, global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>> __Run()
        {
            return self.Status switch
            {
                OrderStatus.Variants.Draft =>
                    (((__line = 45) >= 0 && global::Trulic.Runtime.Internal.Verification.VerificationContext.RecordBranchTaken(0, 0)) ? !(((__line = 46) >= 0 && (global::Trulic.Runtime.Internal.Verification.VerificationContext.RecordGuard(1, 0, 1, (global::Trulic.Runtime.Internal.TrulicEquality.AreEqual<Money>(amount, self.Total))))))
                        ? global::Trulic.Runtime.Result.Error<Order, global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>>(new global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>.Rejected(OrderError.InvalidPayment(self.Total, amount)))
                        :
                    global::Trulic.Runtime.Result.Ok<Order, global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>>(self.__TransitionCopy(Status: ((__line = 45) >= 0 ? OrderStatus.Paid : throw new global::System.InvalidOperationException()))) : throw new global::System.InvalidOperationException()),
                _ => global::Trulic.Runtime.Result.Error<Order, global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>>(new global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>.NotAllowed(self.Status, "Pay")),
            };
        }
    }
    catch (global::System.Exception __thrown) when (global::Trulic.Runtime.Internal.Verification.VerificationContext.Threw(__call, 0, __line, __thrown))
    { throw; }
}
```

</details>

## Try it

With the .NET 11 SDK (C# 15), install the stable CLI from NuGet. Start in an empty folder.

```bash
dotnet tool install --global Trulic.Cli
trulic init Orders.Domain
cd Orders.Domain
dotnet tool restore
dotnet build
dotnet trulic compile
```

The project pins the CLI and packages to the same version. The build generates C#. The last command checks `Double` in `domain/Sample.trulic`.
To try the order rule, replace that file with the [stable order example](https://trulic.io/examples/Orders.trulic) and repeat both builds.
Read `docs/generated/Commerce.Orders.md`.

For the editor, install [Trulic from the Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=trulic.trulic). It uses the `trulic` CLI on your PATH.

### Try the development version

The guides on `main` describe the development version. [Previews and nightlies](docs/guide/getting-started/README.md#previews-and-nightlies) can lag behind it.
For 0.4.0, use the [matching setup guide](https://github.com/trulic/trulic/blob/v0.4.0/docs/getting-started.md).

To build the toolchain from this repository instead, run these commands. The first build downloads the Z3 solver package from GitHub once ([CONTRIBUTING](CONTRIBUTING.md#building)).

```bash
git clone https://github.com/trulic/trulic.git
cd trulic
dotnet build src/Trulic.sln -c Release
dotnet run --project src/Trulic.Cli -c Release --no-build -- compile
dotnet run --project src/Trulic.Cli -c Release --no-build -- show Commerce.Orders.Order.Pay --review
```

The last command shows [the payment rule, its callers and its evidence](docs/guide/tooling/README.md#inspect-one-rule-before-an-edit) in this checkout.
The development CLI can also [trace calls from a .NET application](docs/guide/tooling/README.md#trace-calls-from-a-net-application) and [preview instructions for a coding agent](docs/guide/getting-started/README.md#project-instructions-for-coding-agents).

[Getting Started](docs/guide/getting-started/README.md) covers the source generator setup for your own project, the CLI, and the VS Code extension.

## How Trulic is built

Trulic is built with AI coding agents under human direction and review, including adversarial review rounds run by other agents. Nothing merges on the strength of who wrote it. Every change passes the same gates in CI:

- Unit, end-to-end, language server, and CLI test suites. Every step reads the exit code, so an aborted test host cannot read as a pass.
- CI compiles the examples and standard library. In the docs, it compiles and runs complete modules marked `emit`. It analyses unmarked snippets and skips fragments marked `ignore`.
- Mutation analysis of the toolchain's own `.trulic` modules, as a step of `trulic compile`.
- [Workspace exploration](docs/testing/verification-work.md#workspace-exploration) checks extra inputs with the evaluator and generated C#.
- Differential Z3 cross-checking of the pure-C# internal SMT solver (`TRULIC_SMT_SOLVER=cross-check`), run on focused corpora in every PR and across the full verification suite and dogfood gate on `main` ([ADR-0047](docs/adr/0047-internal-smt-solver-and-z3-cross-check.md)).
- One `trulic` CI job that checks the format, builds the whole system cold, and fails when the committed documentation differs from what the build rendered.

Trulic is also built with Trulic. The toolchain's own decision logic, such as verification outcome folding, diagnostic severity policy, and CLI and language server surface rules, is written in `.trulic` modules compiled into the compiler, verification runtime, CLI, and language server. Their verifications run in CI at full source coverage, and their [rendered documentation](docs/generated/README.md) is committed: each verify row shown there ran, its badge is the real outcome ([ADR-0018](docs/adr/0018-bootstrap-via-checked-in-snapshot.md)), and the `trulic` CI job fails a change that does not regenerate it.

## What Trulic guarantees

- Every function terminates. A [structural fold](docs/language-reference.md#structural-folds) can visit a finite tree. Recursive calls remain illegal.
- Every function is deterministic. Time and identity arrive only as declared capabilities, never ambiently.
- A value that exists is valid. The one exception is a host `default(T)` of a constrained alias, which runs no check ([§3.3](docs/language-reference.md#33-constrained-aliases-validated-types)).
- A value never changes after it exists. What crosses the host boundary, in either direction, is copied or read-only.
- A function can reject only with a rejection it declares.
- A `never ever` claim holds: no route reaches its target.
- Accepted source compiles. Trulic never emits C# that fails to build or means something other than the source.
- Every public function carries the verifications its contract requires, or the build fails.
- The [verification result](docs/language-reference.md#693-four-state-outcome) distinguishes success, failure, missing evidence and a refusal.
- Only a `proven` universal claim establishes the result and defect-freedom for every input in its domain. A `sampled(N)` claim covers only the cases checked.
- The mutation step of `trulic compile` reports edits that the verifications fail to catch, even on the first build without a baseline.
- The documentation is rendered from the same model as the code.

Not guaranteed, on purpose:

- Defects such as overflow, division by zero and out-of-bounds list updates throw at runtime. A list lookup outside the bounds returns `None`.
- [Exploration](docs/language-reference.md#6101-explore-extra-inputs) can find an overflow during the build. Its finite inputs cannot rule out every overflow. Use a check to bound the inputs or use `Rational` for exact arithmetic.
- I/O, persistence, retries, and raw input validation belong to the host.

0.x does not meet all of this yet. A gap between this list and the shipped behaviour is a bug, not a scope decision.

## Where Trulic sits

Trulic enforces a functional core inside an imperative shell.

- **Domain core (Trulic):** business rules, domain invariants, state transitions.
- **Application shell (host code):** I/O, persistence, APIs, validation of raw input, error recovery and retries.

The shell feeds validated data into the core and reacts to the explicit domain outcomes it produces.

## Documentation

| Document | Description |
|----------|-------------|
| [Usage guides](docs/guide/README.md) | [First rule](docs/guide/getting-started/first-rule.md), setup, worked examples, domain modeling, .NET integration and tooling |
| [Language guide](docs/guide/language/README.md) | Short topics on the language, which `trulic guide` prints offline |
| [Reference](docs/reference/README.md) | Syntax, diagnostics, coverage and the documentation schema |
| [Language Reference](docs/language-reference.md) | Full syntax, type system, functions, verification, events, and tags |
| [Diagnostic Codes](docs/diagnostics.md) | `TRULICnnnn` code ranges and the no-renumber stability contract |
| [Decision records](docs/adr/README.md) | Why Trulic makes these design choices |
| [Design Philosophy](docs/design-philosophy.md) | Core philosophy and design principles |
| [Architecture & Tooling](docs/architecture.md) | Compiler pipeline, interoperability, and host integration |
| [Generated Docs](docs/generated/README.md) | Living documentation rendered from every source the root `trulic.json` holds: `examples/`, `stdlib/`, `patterns/`, and the toolchain's own policy modules |
| [Contributing](CONTRIBUTING.md) | Build from source, run tests, project structure |
| [VS Code Extension](vscode-extension/README.md) | Syntax highlighting and language server client for `.trulic` files |

## Sample applications

[Subscription billing](samples/subscription-billing/README.md) is a complete project to read or to start from. An ASP.NET Core API takes requests, EF Core saves the subscriptions in PostgreSQL, a scheduler charges each period, and an outbox sends the events. The rules for prices, trials, failed payments and cancellations are in Trulic, and the tests run against a real database. One of them [runs the same steps against the rules and the application](docs/guide/integration/README.md#158-check-a-host-against-its-rules), and finds a cancellation that is not saved.

[Message consumer](samples/message-consumer/README.md) is a small worker that reads new and saved orders from two queues.

## Examples

- `examples/Shared.trulic`: shared aliases used by other example modules via imports
- `examples/Core.trulic`: core modeling patterns (traits, transitions, deep updates, decision table, division/rounding)
- `examples/EventsAndProjections.trulic`: write-side event emission and read models
- `examples/Governance.trulic`: typed tags, governance metadata, and sanitization boundaries
- `examples/AdvancedPatterns.trulic`: contextual capabilities, generic envelopes, and bytes usage

## Branding

The mark is a gate: a purple lintel that rests on two green pillars, as a claim rests on its evidence. Each colour has one job.

| Colour | Hex | Job |
| ------ | --- | --- |
| Purple | `#7223B5` | Structure: the lintel of the mark, keywords, links, and the active state. |
| Green  | `#07A76E` | Truth: the pillars of the mark, and evidence that held (`proven`, `verified`). |
| Ink    | `#1B1627` | Text, surfaces, and borders. A grey with a purple tint. |
| Sky    | `#026295` | A `sampled` claim: evidence, not proof. |
| Amber  | `#765601` | Trust: a `refused` claim and an `extern`. |
| Orange | `#924200` | An `unverified` claim. |
| Rose   | `#AC003F` | Rejection: a `failed` claim, an error, and an unmet obligation. |
| Teal   | `#01696E` | Types and capabilities in code. |

[The brand guide](docs/brand/README.md) holds the full ramps, the dark-mode values, the variants of the mark, and the badge of each claim result.

## Sponsor

If Trulic helps you, you can [sponsor its development on GitHub](https://github.com/sponsors/trulic).

## License

MIT, see [LICENSE](LICENSE).
