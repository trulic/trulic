# Trulic

<img src="logo.png" alt="Trulic logo" width="96" align="left" />

Trulic (from Truth + Logic) is a small language for the rules at the core of a business application: what is valid, which state transitions are allowed, and how decisions follow from inputs. You write `.trulic` modules. The toolchain compiles them to C# through a .NET source generator, runs the verifications written beside each function, and renders documentation from the same model. The host application keeps I/O, persistence, and orchestration.

> [!IMPORTANT]
> Trulic 0.x is an early preview. The generated C# ABI, the `Trulic.Runtime` ABI, the `trulic.json` schema, and `.trulic` source compatibility may change between 0.x releases without a migration path.

## Example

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
    Pay(amount: Money): Draft => Paid
      check amount == Total rejects OrderError.InvalidPayment { Expected: Total, Received: amount }

    Ship: Paid => Shipped
    Cancel(reason: String): [Draft, Paid] => Cancelled(reason)

    never ever Shipped => Draft because "A shipped order cannot return to draft"

    verify "lifecycle" {
      Pay(Order.Draft, 20.00) is { Status: OrderStatus.Paid }
      Pay(Order.Draft, 19.99) rejects OrderError.InvalidPayment
      Ship(Order.Draft with { Status: OrderStatus.Paid }) is { Status: OrderStatus.Shipped }
      Ship(Order.Draft) rejects NotAllowed
      Cancel(Order.Draft, "customer request") is {
        Status: OrderStatus.Cancelled { Reason: "customer request" },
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

pure AmountDue(order: Order, discount: Rate): Money
  verify "discount applies to the total" {
    (Order.Draft, 0.10) == 18.00
    (Order.Draft, 0.00) == 20.00
  }
  verify "no discount leaves the total unchanged" forall (order) {
    (order, 0.0) == order.Total
  }
{
  return order.Total * (1.0 - discount);
}

contextual IsOverdue(order: Order): Boolean
  using [Moment]
  verify "overdue is judged against the supplied clock" {
    (Order.Draft, Moment: "2026-03-02T00:00:00Z") == true
    (Order.Draft, Moment: "2026-03-01T00:00:00Z") == false
    (Order.Draft, Moment: "2026-02-01T00:00:00Z") == false
    (Order.Draft with { Status: OrderStatus.Paid }, Moment: "2026-03-02T00:00:00Z") == false
  }
{
  return order.Status == OrderStatus.Draft && Moment > order.DueAt;
}
```

Every block runs. `trulic compile` executes each `verify` row, and the build fails when a public function lacks the verifications its contract requires. The `transitions` block is the only place that may change `Status`, and the `never ever` claim is checked against every route through the graph. `IsOverdue` never reads the system clock: the host supplies `Moment`, and each verify row supplies its own. The `verify … forall` claim on `AmountDue` is not run: the SMT solver proves it for every `Order`, where the two rows above it check two. When Z3 refuses a claim, the sampler answers it and the badge reads `sampled(N)`, never `proven`; when to reach for `forall` is in the [usage guide](docs/usage-guide.md#7a-beyond-verify-verify--forall).

The module is [`examples/Orders.trulic`](examples/Orders.trulic), quoted here verbatim, and `ReadmeExampleTests` holds the two equal. The documentation Trulic renders from it is [`docs/generated/Commerce.Orders.md`](docs/generated/Commerce.Orders.md), state diagram included. The same test compiles and runs the host program below and compares its output with the lines quoted under it.

### From the host

The shell constructs values, calls transitions and functions, and decides what a rejection means. The clock is a parameter, so the domain never reads it:

```csharp
using Commerce.Orders;
using Trulic.Runtime;

var order = new Order(
    Id: Guid.NewGuid(),
    Total: Money.Create(Rational.FromDecimal(20.00m)).Value,
    DueAt: new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
    Status: OrderStatus.Draft);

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
Console.WriteLine(order.AmountDue(0.10m));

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
public readonly record struct Money                     // implicit from Rational; each construction but default runs the check
{
    public Money(Rational Value);
    public static Money Create(Rational value);
}

public readonly record struct Rate                      // the same shape as Money
{
    public Rate(decimal Value);
    public static Rate Create(decimal value);
}

public abstract record OrderStatus                       // one sealed record per variant under Variants
{
    public static readonly OrderStatus Draft;
    public static readonly OrderStatus Paid;
    public static readonly OrderStatus Shipped;
    public static OrderStatus Cancelled(string reason);
}

public abstract record OrderError                        // exactly the members the module declares
{
    public static readonly OrderError InvalidMoney;
    public static readonly OrderError InvalidRate;
    public static OrderError InvalidPayment(Money expected, Money received);
}

public sealed record Order(Guid Id, Money Total, DateTimeOffset DueAt, OrderStatus Status)
{
    public static readonly Order Draft;                  // the example block
    public static ParseResult<Order> Parse(IReadOnlyDictionary<string, object?> input);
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

internal static global::Trulic.Runtime.Result<Order, global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>> Pay__Body(Order self, Money amount)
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
                    (((__line = 43) >= 0 && global::Trulic.Runtime.Internal.Verification.VerificationContext.RecordBranchTaken(0, 0)) ? !(((__line = 44) >= 0 && (global::Trulic.Runtime.Internal.Verification.VerificationContext.RecordGuard(1, 0, 1, (global::Trulic.Runtime.Internal.TrulicEquality.AreEqual<Money>(amount, self.Total))))))
                        ? global::Trulic.Runtime.Result.Error<Order, global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>>(new global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>.Rejected(OrderError.InvalidPayment(self.Total, amount)))
                        :
                    global::Trulic.Runtime.Result.Ok<Order, global::Trulic.Runtime.TransitionRejection<OrderStatus, OrderError>>(self with { Status = ((__line = 43) >= 0 ? OrderStatus.Paid : throw new global::System.InvalidOperationException()) }) : throw new global::System.InvalidOperationException()),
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

Nothing is published to NuGet or the VS Code Marketplace yet. Build the toolchain from this repository. It needs the .NET 10 SDK, and the first build downloads the Z3 solver package from GitHub once ([CONTRIBUTING](CONTRIBUTING.md#building)).

```bash
git clone https://github.com/trulic/trulic.git
cd trulic
dotnet build src/Trulic.sln -c Release
dotnet run --project src/Trulic.Cli -c Release --no-build -- compile
```

[Getting Started](docs/getting-started.md) covers the source generator setup for your own project, the CLI, and the VS Code extension.

## How Trulic is built

Trulic is built with AI coding agents under human direction and review, including adversarial review rounds run by other agents. Nothing merges on the strength of who wrote it. Every change passes the same gates in CI:

- Unit, end-to-end, language server, and CLI test suites. Every step reads the exit code, so an aborted test host cannot read as a pass.
- Every example, standard library module, and documentation snippet is parsed, analysed, emitted to C#, and compiled by Roslyn.
- A corpus of captured defect repros (`src/Trulic.Compiler.Tests.E2E/probes/`) whose classification must hold in both directions: a fixed defect fails the gate until its entry is updated, and a regression fails it again.
- Mutation analysis of the toolchain's own `.trulic` modules, as a step of `trulic compile`.
- Differential Z3 cross-checking of the pure-C# internal SMT solver (`TRULIC_SMT_SOLVER=cross-check`), run on focused corpora in every PR and across the full verification suite and dogfood gate on `main` ([ADR-0047](docs/adr/0047-internal-smt-solver-and-z3-cross-check.md)).
- One `trulic` CI job that checks the format, builds the whole system cold, and fails when the committed documentation differs from what the build rendered.

Trulic is also built with Trulic. The toolchain's own decision logic, such as verification outcome folding, diagnostic severity policy, and CLI and language server surface rules, is written in `.trulic` modules compiled into the compiler, verification runtime, CLI, and language server. Their verifications run in CI at full source coverage, and their [rendered documentation](docs/generated/README.md) is committed: each verify row shown there ran, its badge is the real outcome ([ADR-0018](docs/adr/0018-bootstrap-via-checked-in-snapshot.md)), and the `trulic` CI job fails a change that does not regenerate it.

Manual and local Stryker measurements are separate from the per-change gates.

## What Trulic guarantees

- Every function terminates. Recursion is rejected.
- Every function is deterministic. Time and identity arrive only as declared capabilities, never ambiently.
- A value that exists is valid. The one exception is a host `default(T)` of a constrained alias, which runs no check ([§3.3](docs/language-reference.md#33-constrained-aliases-validated-types)).
- A value never changes after it exists. What crosses the host boundary, in either direction, is copied or read-only.
- A function exits only through the rejections it declares.
- A `never ever` claim holds: no route reaches its target.
- Accepted source compiles. Trulic never emits C# that fails to build or means something other than the source.
- Every public function carries the verifications its contract requires, or the build fails.
- A verdict is Verified, Failed, Unverified, or Refused. Trulic refuses out loud rather than reporting a weaker check as green.
- Verified means the claim holds and no defect is reachable. Optional Z3 proof artifacts preserve the primary proof query without changing this verdict ([ADR-0035](docs/adr/0035-opt-in-z3-proof-artifacts.md)).
- The mutation step of `trulic compile` reports edits that the verifications fail to catch, even on the first build without a baseline.
- The documentation is rendered from the same model as the code.

Not guaranteed, on purpose:

- Defects throw. Overflow, division by zero, and out-of-bounds indexing are programmer errors, not domain outcomes.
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
| [Getting Started](docs/getting-started.md) | Setup, first example, CLI, and IDE integration |
| [Usage Guide](docs/usage-guide.md) | Practical walkthrough of modeling domains with Trulic |
| [Language Reference](docs/language-reference.md) | Full syntax, type system, functions, verification, events, and tags |
| [Diagnostic Codes](docs/diagnostics.md) | `TRULICnnnn` code ranges and the no-renumber stability contract |
| [Design Philosophy](docs/design-philosophy.md) | Core philosophy and design principles |
| [Architecture & Tooling](docs/architecture.md) | Compiler pipeline, interoperability, and host integration |
| [Generated Docs](docs/generated/README.md) | Living documentation rendered from every source the root `trulic.json` holds: `examples/`, `stdlib/`, `patterns/`, and the toolchain's own policy modules |
| [Contributing](CONTRIBUTING.md) | Build from source, run tests, project structure |
| [VS Code Extension](vscode-extension/README.md) | Syntax highlighting and language server client for `.trulic` files |

## Examples

- `examples/Shared.trulic`: shared aliases used by other example modules via imports
- `examples/Core.trulic`: core modeling patterns (traits, transitions, deep updates, decision table, division/rounding)
- `examples/EventsAndProjections.trulic`: write-side event emission and read models
- `examples/Governance.trulic`: typed tags, governance metadata, and sanitization boundaries
- `examples/AdvancedPatterns.trulic`: contextual capabilities, generic envelopes, and bytes usage

## Mutation score

<!-- mutation-score:start -->
[![Mutation score](https://img.shields.io/badge/mutation-69.6%25-yellow)](https://github.com/trulic/trulic/actions/workflows/mutation.yml)
<!-- mutation-score:end -->

The badge scores `Trulic.Compiler`'s C# against the unit suite `Trulic.Compiler.Tests` alone, so it is a floor on assertion quality rather than a measure of how much of the repo is pinned.

A manually dispatched hosted run can refresh the badge and table, and only a complete score at or above the floor writes them. Full local runs are the default; shard targets are aspirational. See [CONTRIBUTING](CONTRIBUTING.md#mutation-testing).

<!-- mutation-shards:start -->
**All shards: 70% (floor 65%)** · **Semantic core (analysis + syntax + codegen-core): 68%**

| Shard | Score | Target | |
|---|---|---:|:--:|
| `analysis` | 63% | 90% | 🔴 |
| `syntax` | 78% | 90% | 🔴 |
| `codegen-core` | 74% | 85% | 🔴 |
| `codegen-docs` | 76% | 70% | 🟢 |
| `formatting` | 89% | 70% | 🟢 |
| `misc` | 78% | 80% | 🔴 |

Measurement: mixed GitHub/Linux and local/Windows reports at source
`5701355a27d3618099af0bfed8e0db34489bbaa2`.
<!-- mutation-shards:end -->

## Branding

| Color Name      | Hex Code | Usage                                                                                                                                                                  |
| --------------- | -------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Luminous Purple | #7C3AED  | The primary structural color. Applied to the emblem's canopy, core syntax keywords (shape, pure, verify), active UI states, and primary hyperlinks.                    |
| Vibrant Emerald | #10B981  | The semantic color of truth. Applied exclusively to passing verifications, valid state transitions, successful terminal output, and type names in syntax highlighting. |
| Purple Tint     | #F5F3FF  | Used for foundational surfaces. Applied as a background wash to group related logic blocks, highlight active IDE lines, and separate documentation sections.           |
| Deep Slate      | #0F172A  | The framing color. Applied to primary narrative typography, dark-mode code backgrounds, IDE window bounds, and structural layout borders.                              |
| Explicit Rose   | #E11D48  | The semantic color of rejection. Applied exclusively to compiler errors, unmet verification obligations, rejected domain transitions, and invalid inputs.              |

## License

MIT, see [LICENSE](LICENSE).
