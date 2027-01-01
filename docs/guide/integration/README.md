# Integrate Trulic with a .NET application

- [Call a shipping rule from C#](#call-a-shipping-rule-from-c)
- [15.1 Preconditions for Cross-Aggregate Facts](#151-preconditions-for-cross-aggregate-facts)
- [15.2 Time-Based Rules and Scheduled Triggers](#152-time-based-rules-and-scheduled-triggers)
- [15.3 Accumulating Boundary Validation](#153-accumulating-boundary-validation)
- [15.4 Governed Creation, Atomic Updates, and Restoration](#154-governed-creation-atomic-updates-and-restoration)
- [15.5 Standalone Domain Library Layout](#155-standalone-domain-library-layout)
- [15.6 Release a domain library as a package](#156-release-a-domain-library-as-a-package)
- [15.7 Use examples in C# tests](#157-use-examples-in-c-tests)
- [15.8 Check a host against its rules](#158-check-a-host-against-its-rules)
- [Implement a library primitive in C#](#implement-a-library-primitive-in-c)

## Call a shipping rule from C#

A basket of 50.00 ships free. A basket of 49.99 costs 4.90 to ship.
The application supplies the time when it checks whether the parcel is late.

In a [domain library](../getting-started/README.md#standalone-domain-library-recommended), replace the starter module with this file.
Run `dotnet trulic compile` in the library folder.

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

The row at 50.00 catches a change from `>=` to `>`. The empty basket tests the refusal at that same threshold.
The claim limits the fee to 4.90 for baskets with at least one item.

Reference the domain library from a .NET console application. Use this code in `Program.cs`.
The application parses the subtotal and decides how to present a rejection.
It supplies a fixed instant one second after the deadline so you can repeat the example.

```csharp
using Shop.Shipping;
using Trulic.Runtime;

ParseResult<Money> subtotal = Money.Parse(49.99m);
if (!subtotal.IsSuccess)
{
    Console.WriteLine(string.Join("; ", subtotal.Errors));
    return;
}

// A function with `rejects` returns Result<T, E>. The host decides what each rejection means.
Result<Money, ShippingError> fee = subtotal.Value.ShippingFee(1);
Console.WriteLine(fee.Match(
    ok: f => FormattableString.Invariant($"fee {f.Value.ToDecimalExact()}"),
    error: e => e is ShippingError.Variants.EmptyBasket ? "empty basket" : $"rejected: {e}"));

// A capability is a parameter. The host supplies the instant.
var promised = DateTimeOffset.Parse("2026-03-01T12:00:00Z");
Console.WriteLine(ShippingFunctions.IsLate(promised, promised.AddSeconds(1)));
```

Run `dotnet run` in the application folder. The program prints `fee 4.9` and then `True`.

### Check the outcome at the call site

In the shipping example, keep the call to `fee.Match`. A bare call to
`ShippingFee` loses both the fee and a possible rejection (`TRULICA002`).
An explicit discard acknowledges a result. The analyzer cannot tell whether
the application later delivers the events.
For a host check, await the task so that a failure reaches the test runner.

Pass an offset with an instant. If an application supplies `DateTime`
through an implicit conversion, the machine can choose the offset
(`TRULICA001`). Keep the `DateTimeOffset` from the input or clock.

Use `Create` to construct a constrained alias. A C# default can violate its
checks (`TRULICA003`) or leave validity unknown (`TRULICA004`). For a
comparison between unrelated aliases (`TRULICA005`), check which quantity
each side represents. See [Aliases](../language/aliases.md) and
[the C# guide](../language/host.md).

## 15. Boundary Patterns

Some domain rules depend on facts that Trulic functions cannot compute themselves — uniqueness across an aggregate boundary, an authorization check against an identity service, an availability lookup. These facts require I/O, and the closed capability set contains only `Moment`, `CauseId`, and `Collation`. The patterns in this section show how the host supplies the missing data so the rule itself still lives in Trulic.

The [subscription billing sample](../../../samples/subscription-billing/README.md) uses them together in one application: an ASP.NET Core API with PostgreSQL, a scheduler and an outbox.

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

The email lookup describes one instant. Two requests can both see an available address.
Enforce uniqueness at the database too, as the [billing sample](../../../samples/subscription-billing/Billing.Api/Data/BillingDb.cs) does.
Handle a conflict at the save as a second attempt to claim the address.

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
- **An entity can have more than one scheduled action.** Let one function return the next action and its time, as [`NextStepOf`](../../../samples/subscription-billing/Billing/Subscriptions.trulic) does for a renewal, a new payment attempt and a final cancellation. One column and one query then serve all of them.

#### "Thirty days" and "one month" are different types

`Duration("P30D")` means an exact count of ticks. The example checks one start date.
A proof over all activation times would need a bound. Adding thirty days to 31 December 9999 exceeds the range of `Instant`.

A calendar month depends on the start date. Use `a.plus(span)` or `a.plusClamping(span)` for a `Date` or `LocalDateTime`.
Keep concrete examples for calendar operations that the prover cannot model.

Write "thirty days" when the rule means thirty days. Write
`CalendarDuration.Months(1)` when it means the same day next month — and then
choose between the two members, because 31 January has no same-day next month
and that is the whole reason there are two. The [time guide](../language/time.md) shows both answers and the effect of a clock change.

For a recurring rule, pass the schedule to the function as data. The host decides when to run it.

### 15.3 Accumulating Boundary Validation

§15.1 covers the facts the host *gathers* before calling Trulic. This section covers the other half of the boundary: how the host *wraps raw input on its way in*. The domain core validates fail-fast — the first invalid value stops construction. A UX form, an API endpoint, or a CSV import needs the opposite: **every** error at once, anchored to where it occurred.

Use a public type for raw input. If your host calls `Parse` on a private type,
remove `private` from the type and expose the types in its fields.
A private payload keeps its JSON format when a public rule emits it.
See [visibility and the host boundary](../../language-reference.md#2-file-structure--modules).

Generated boundary parsers offer two entry points.

- `Parse(input) → ParseResult<T>` — all errors at once (accepts raw data or an `Input<T>`).
- `ParseInput(raw) → Input<T>` (and `Input.From<T>(raw)`, `JsonSerializer.Deserialize<Input<T>>(json)`) — supplied-field validation for partial forms without a domain value.

The `input` is framework-agnostic untyped data — an `IReadOnlyDictionary<string, object?>` for a shape, `object?` for a scalar alias, `IReadOnlyList<object?>` for a list. JSON deserializers, form collections, and CSV rows all map onto it. Values may be boxed CLR primitives (as Newtonsoft, form, and CSV layers produce) or `System.Text.Json.JsonElement` (as `System.Text.Json` produces when deserializing to `object`) — the generated parser unwraps `JsonElement` scalars, objects, and arrays automatically. Numeric boundary conversion is exact. Boxed integers and supplied Decimal values retain their value; boxed float/double values are rejected as `InvalidFormat`, including integral ones. JSON number tokens retain their original text until exact conversion. Integer and Decimal fields reject values they cannot represent exactly. Rational fields accept exact decimal or fraction text; canonical output is fraction text, or whole-number text when the denominator is one. Exponent text is unsupported. No conversion recovers information lost before the boundary.

#### The contract

A `ParseError` carries a structural **`Path`**, a stable **`Code`**, an optional **`Message`**, and an optional **`Meta`** payload. The wire schema covers completed parses. A completed `ParseResult` carries a `Value` if and only if its `Errors` list is empty. The full contract — schema, path format, error-code vocabulary, draft-mode rules, accumulation order — is locked in `docs/spec/parse-result.schema.json`, versioned in `docs/spec/parse-result.CHANGELOG.md`, with the code vocabulary in `docs/parse-codes.md`.

**Paths** mirror the language's deep-path syntax (language-reference §5.2) and use the field names verbatim by default (`"pascal"`): `""` is the root, `Email` a field, `Items[1].Quantity` a list element's field, `Tags["region"]` a map entry. Set `{ "boundary": { "casing": "camel" } }` in `trulic.json` to emit camelCase JSON keys and camelCase `ParseError.Path` segments (`email`, `items[1].quantity`). If two fields normalize to the same wire name, analysis rejects both declarations with `TRULIC2198`; an invalid `boundary` setting fails with `TRULIC4022`.

**Accumulation order** is deterministic: declaration order of fields, depth-first through nested shapes, index order through lists, lexicographic key order through maps. Cross-field shape-level checks accumulate *after* all per-field checks for that shape.

**Absent vs null.** For an `Option` field, `null` ≡ absent ≡ `None` — a present-but-null key and an omitted key are indistinguishable and both bind to `None`. This is the v1 boundary contract, matching how mainstream JSON serializers render an unset optional as an explicit `null`. (PATCH-style *clear-vs-leave-unchanged* is a distinct concern, not expressible through this collapse.) For a **required** field, `null` and absent likewise carry the same code — `MissingRequired`; they differ only in draft mode (see below).

This fragment shows the checks on the fields and the whole form. It omits the rules and rows that exercise the total check.

```trulic
type Sku: String
type Quantity: Integer
  check value > 0 rejects InvalidQuantity
  verify "positive quantity" {
    (0) rejects InvalidQuantity
    (1) == 1
  }

type Email: String
  check value.contains("@") rejects InvalidEmail
  verify "address contains an at sign" {
    ("nope") rejects InvalidEmail
    ("a@example.com") == "a@example.com"
  }

type Money: Rational

shape LineItem {
  Sku: Sku
  Quantity: Quantity
}

shape OrderForm {
  Email: Email
  Items: List<LineItem>         // nested shapes, index-anchored
  Subtotal: Money
  Total: Money
  check Total >= Subtotal       // references two fields — a cross-field check
    rejects InvalidTotal
    because "Total cannot be less than subtotal"
}
```

For the input `{ Email: "nope", Items: [{ Sku: "OK", Quantity: 0 }], Subtotal: 50, Total: 10 }`, the following excerpt shows all three errors from `Parse` in order.

```json
{
  "IsSuccess": false,
  "Errors": [
    { "Path": "Email",             "Code": "InvalidEmail" },
    { "Path": "Items[0].Quantity", "Code": "InvalidQuantity" },
    { "Path": "", "Code": "Custom:InvalidTotal", "Message": "Total cannot be less than subtotal" }
  ]
}
```

`InvalidEmail` and `InvalidQuantity` come from the typed aliases `Email` and `Quantity`. The code for a failed `check` is resolved **name-first**: a recognized standard name or the `Invalid<AliasName>` family is emitted verbatim; otherwise, for a single-subject check, an unambiguous predicate shape *rescues* a would-be `Custom:` to a standard code (a numeric range → `OutOfRange`, a `.Length` bound → `InvalidLength`, a required non-empty list → `EmptyList`); anything else is `Custom:<Kind>`. The full rule is in `docs/parse-codes.md`.

The parser can check `Total >= Subtotal` as soon as both amounts parse.
The invalid email and quantity do not suppress that check. The empty path identifies the form as a whole.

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
        errors.Add(new ParseError("Email", "InvalidEmail"));   // The field has a tag with redacts.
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

Declare `tag PII redacts` to keep a rejected `@PII` value out of `Message` and `Meta`.
The parser also hides malformed values inside a protected shape, list or map. The error keeps the path and code.

#### Partial forms with `Input<T>`

`Input<T>` is for in-progress form input — the user has not filled every field yet, but each *supplied* field must already be valid. `T.ParseInput(raw)`, `Input.From<T>(raw)`, and `JsonSerializer.Deserialize<Input<T>>(json)` always produce an `Input<T>`. It **skips** `MissingRequired` for **absent** fields, every cross-field check, and any check on an absent field; it **enforces** every check on supplied fields, nested-shape validation (recursively), and union discriminator validation. An **explicit `null`** on a required field is *not* an unfilled field — it is an affirmatively-sent invalid value, so it is reported as `MissingRequired`.

Inspect `input.Raw` to read the original input, `input.Errors` or `input.ToErrorMap(...)` for supplied-field failures, and `input.IsValid` to check whether supplied fields are clean. A dictionary key lookup distinguishes an omitted field from a field supplied as zero. Optional null and omission both bind to `None` during full parsing.

An empty error list alone cannot authorize an action. A partial form can omit
required fields. An [untouched result](../../language-reference.md#46-typed-net-calls)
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

**The response.** Both return status 400 with the errors in `ValidationProblemDetails`.
This excerpt uses camel case and assumes valid totals.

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

[ADR-0110](../../adr/0110-parse-errors-in-openapi.md) gives the reasons.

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

If a command affects other entities, [run the transaction](../language/transactions.md) before you save any change.
For a read model, [replay stored facts](../language/events.md) to rebuild state without new events.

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

The [subscription billing sample](../../../samples/subscription-billing/Billing.Api/Data/Rows.cs) has the complete mapping, with tests on PostgreSQL.

#### Read messages

A message can hold a request or a copy of a saved value, and the payload looks the same. The contract of the queue selects the reader, never a field of the message. The [message consumer sample](../../../samples/message-consumer/README.md) runs both readers on one payload. It also shows what the host checks: the sender, the revision and a failed read.

#### Migration checklist

- Replace `new CheckedRecord(...)` with `CheckedRecord.Create(...)` (or `Parse`).
- Replace C# `record with { ... }` on checked records with `record.With(...)`, and on governed records with `<Type>Transitions.<Action>(...)`.
- Replace `T.Parse(storedRow)` or default `JsonSerializer.Deserialize<T>(storedJson)` in repositories that load non-initial states with `restorer.Restore<T>(storedRow)` or `JsonSerializer.Deserialize<T>(storedJson, restorer.CreateJsonOptions())`.
- Remove any production references to `example` fixtures (`TRULIC2199`); examples remain available only in `verify`, `forall`, other examples, the editor, living documentation, and [C# test projects](#157-use-examples-in-c-tests).

### 15.5 Standalone Domain Library Layout

When multiple applications — such as an API and a background worker — share one domain model, keep the `.trulic` modules in a **standalone domain library** `.csproj` and reference it from each host through `<ProjectReference>` ([ADR-0058](../../adr/0058-standalone-domain-library-boundary.md)):

```text
src/
  Orders.Domain/          # trulic.json ("layout": "library", default) + *.trulic
  Orders.Api/             # <ProjectReference Include="../Orders.Domain/Orders.Domain.csproj" />
  Orders.Worker/          # <ProjectReference Include="../Orders.Domain/Orders.Domain.csproj" />
```

1. **Scaffold the standalone library first.** `trulic init src/Orders.Domain --name Orders.Domain` creates a `net11.0` library project referencing `Trulic.SourceGenerator` and `Trulic.Runtime`, and a default `trulic.json` (`"layout": "library"`).
2. **Keep host code outside the library.** Repositories, endpoints, workers, and test fixtures live in host projects. In `"layout": "library"`, the build accepts only generated domain code, required SDK build infrastructure, and handwritten C# files named by an `extern module ... impl "..."` clause. Any other `.cs` input — including linked or explicitly included `<Compile>` files — fails `dotnet build` (in Debug and Release, even with host analyzers disabled) with locked error `TRULIC4024` naming the file. `trulic compile` reports `TRULIC4024` only for a project folder without a `.csproj`; with one, the build owns the check ([ADR-0058](../../adr/0058-standalone-domain-library-boundary.md)).
3. **Keep `extern` implementation files pure and narrow.** Declared `impl` files retain all purity checks (`TRULIC3011`) and may declare only the declaring extern module's `static partial class <ModuleLeaf>Functions` with `private static` implementations, helpers, and constant tables. Omit the class access modifier. Remove `public` from an existing class if the module has only bare externs. A conflict with the generated class fails with `TRULIC4025`. Extra types, subclasses, non-private helpers, mutable static state, `using` aliases, conditional compilation (`#if`), assembly attributes, or top-level statements fail with locked error `TRULIC4025` in both `dotnet build` and `trulic compile`.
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
[ADR-0112](../../adr/0112-bind-a-package-to-its-evidence.md) gives the reasons and the limits.

### 15.7 Use examples in C# tests

A test of a repository or an endpoint needs valid values. The rules already have them as [attached examples](../../language-reference.md#8-attached-examples). Set `TrulicExamples="true"` on the reference from the test project to the domain library, and add the generator:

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

[ADR-0113](../../adr/0113-examples-in-test-projects.md) gives the reasons.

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
- **A step can be a type of your test.** For a rule with `using [Moment]`, write `record At(DateTimeOffset Time, Order.Command Command)`. Pass `step.Time` to `Apply`, and set the clock of the application to it. A [fact](../../language-reference.md#361-declarative-state-transitions-transitions-block) works as a step too.
- **The report shows the values of the steps.** Do not use the data of a real customer. A field with a tag that `redacts` shows only that it differs.
- **The check covers the cases that you list.** It runs one step at a time, so it finds no race between two requests.

[The subscription sample](../../../samples/subscription-billing/Billing.Tests/HostCheckTests.cs) checks an API with PostgreSQL and finds a cancellation that is not saved. [ADR-0116](../../adr/0116-check-a-host-in-its-own-tests.md) gives the reasons.

#### Export a host test

Keep the report when a test fails. This excerpt replaces the call in the test above.
Here `cases` holds the same cases and `OrderService` belongs to the application under test.

```csharp
var test = GetType().GetMethod(nameof(TheHostFollowsTheRules))!;
void Save(HostReport report) =>
    File.WriteAllText("checkout.json", report.ToJson(test, typeof(OrderService).Assembly));

try
{
    Save(await HostCheck.RunAsync(new OrderHost(db, service),
        (order, command) => OrderTransitions.Apply(order, command), cases));
}
catch (HostCheckException failure)
{
    Save(failure.Report);
    throw;
}
```

Use a separate file for each run. Give `ToJson` the loaded application assembly and each helper assembly that the reviewer will select.
It includes the library of the state automatically. Use a Release build with a separate domain library.
Keep the binaries with the report. The recipient needs them to [review the test](../tooling/README.md#review-a-host-test).

The export identifies the test by its type and method. It numbers cases and steps from one in the order you gave them.
Keep identifiers safe to share. The export omits case names, input and result values, map keys and exception text.
The local test log can still hold private data.

## Implement a library primitive in C#

Use an `extern` module when a library supplies a deterministic operation
that a rule needs but Trulic cannot express. If the operation already exists,
[import the library](../language/stdlib.md). Keep database access, randomness
and the clock in the application.

### Connect the declaration and implementation

This example adapts [Standard.Encoding](../../../stdlib/Encoding.trulic)
and its [C# implementation](../../../stdlib/Encoding.impl.cs). The module
binds a file relative to its own folder.

```trulic ignore
extern module Standard.Encoding impl "Encoding.impl.cs"

public extern ToHex(data: Bytes): String
  because "TrulicBytes.ToString writes two lowercase hex digits per byte, in order, and never fails"
  verify "RFC 4648 hex encoding" {
    (Bytes.Empty) == ""
    (Bytes.FromString("abc")) == "616263"
  }
```

```csharp
using Trulic.Runtime;

namespace Standard.Encoding;

static partial class EncodingFunctions
{
    private static partial string ToHex__Impl(TrulicBytes data) => data.ToString();
}
```

The final segment of the module name gives `EncodingFunctions`. The compiler
supplies the public wrapper. Implement the private partial method with the
suffix `__Impl`. Use `TrulicBytes` for `Bytes`. A bare `extern` limits the
operation to the library. Use `public extern` to export it.

### Decide how to report a failure

- `ToHex` returns a string. Its wrapper converts an unexpected exception to
  `ExternFault.Unexpected`. The caller must handle or declare the refusal.
- `FromHex` declares `Result<Bytes, EncodingError>`. Its implementation can
  reject malformed input with a specific error. Its wrapper adds `Unexpected`
  to that error type. Use this form when a caller must distinguish expected failures.

### Check the boundary

Copy both full files into a starter library. Follow the [label example](../language/stdlib.md)
to call `ToHex`. Run `trulic compile` in the library. It checks purity and runs
the concrete examples against the implementation. A `forall` claim on an
extern cannot inspect the C# body (`TRULIC2043`).

A missing implementation file gives `TRULIC3012`. An ambient input such as
`DateTime.UtcNow` violates the purity check (`TRULIC3011`). Pass the time
from the application to a [contextual rule](../language/capabilities.md) instead.
See the [extern contract](../../language-reference.md#extern-functions) for
the allowed declarations, preconditions and implementation constraints.
