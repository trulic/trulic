# Subscription billing

A complete application with Trulic at its centre: an ASP.NET Core API, PostgreSQL through EF Core, a scheduler and an outbox. A customer registers, starts a trial, pays each period and can cancel. Four failed payments end the subscription.

The sample shows how the parts connect. It is not ready for production: it has no sign-in, no rate limits, no monitoring, no refunds and no taxes, and its payment provider is a stand-in. A month is 30 days, and a customer who cancels can start a new trial.

## Which part does what

| Question | Answered by |
| --- | --- |
| Can this subscription renew now, what does it cost, and which state follows? | The rules in [`Billing`](Billing) |
| Is this email address free? | The API looks it up and gives the fact to the rule [`Register`](Billing/Customers.trulic), which refuses the request |
| When does the application look for work? | [`BillingWorker`](Billing.Api/BillingWorker.cs), each five seconds |
| How is a decision saved? | [`SubscriptionCommands`](Billing.Api/SubscriptionCommands.cs) saves the new state and its events in one transaction |
| What if the process stops before an event goes out? | [`Outbox`](Billing.Api/Outbox.cs) sends it again |
| What if the payment provider does not answer? | [`Outbox`](Billing.Api/Outbox.cs) sends the events of the other subscriptions, and tries again after a minute |

Four places are worth a look:

- **The same status loads from the database but fails in a request.** A request can only create, so `Subscription.Parse` refuses `Active`. [`Rows.cs`](Billing.Api/Data/Rows.cs) uses a `DomainRestorer`, which accepts each state and still runs each check. A row that fails a check stays as it is, and the error names the path and the code without the value.
- **One function plans all scheduled work.** [`NextStepOf`](Billing/Subscriptions.trulic) returns the next step of a subscription and its time. The row keeps the time in a column with an index. The worker reads the state again before it acts, so a renewal that arrives after a cancellation does nothing.
- **Two requests at the same time get the answer of the rule.** A unique index and a row version stop the second write. [`DecideAsync`](Billing.Api/Data/BillingDb.cs) then runs the rule again on the new facts, so the client sees `EmailTaken` and no database error.
- **The reports come from the events.** [`Reports.trulic`](Billing/Reports.trulic) computes the active subscribers, the monthly revenue and the churn.

## Run it

You need the .NET 11 SDK and Docker. From a release tag:

```bash
dotnet tool install --global Trulic.Cli
(cd Billing && trulic compile)
docker compose up -d --wait
dotnet run --project Billing.Api
```

Then register a customer, and start a subscription with the ID from the answer:

```bash
curl localhost:5080/customers --json '{ "name": "Ada", "email": "ada@example.com", "paymentToken": "tok_ada" }'
curl localhost:5080/subscriptions --json '{ "customerId": "<id>", "planId": "solo" }'
```

An email address without `@` gives `{ "email": ["InvalidEmail"] }` with the status 400. So does `Ada@example.com`, because another form of one address could open a second account. The guide to the rules is at <http://localhost:5080/rules>.

From another commit, `bash samples/test.sh` in the root of the repository builds the Trulic packages first and runs each sample.

## Test it

```bash
dotnet test
```

- [`Billing.Verify`](Billing.Verify) shows each row of the rules as a test. It has no code.
- [`Billing.Tests`](Billing.Tests) tests what the C# adds, through HTTP and a real database. The tests move the clock, so [`LifecycleTests`](Billing.Tests/LifecycleTests.cs) shows a whole year of a subscription. They start from [examples of the rules](../../docs/guide/integration/README.md#157-use-examples-in-c-tests), such as `SubscriptionExamples.Active`. [`HostCheckTests`](Billing.Tests/HostCheckTests.cs) runs the same steps [against the rules and the application](../../docs/guide/integration/README.md#158-check-a-host-against-its-rules). When a trigger in the database loses a cancellation, the check names that step.

In a repository of its own, the same commands are the pipeline in GitHub Actions:

```yaml
jobs:
  test:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with: { dotnet-version: 11.0.x }
      - run: dotnet tool install --global Trulic.Cli
      - run: trulic compile
        working-directory: Billing
      - run: docker compose up -d --wait
      - run: dotnet test
```

This repository does not commit the generated guide of the sample. To commit yours and refuse a change that forgets it, add [the drift step](../../docs/guide/getting-started/README.md#ci-pattern).

### Replay a failure

A provider accepts a charge, but the worker gets no reply. Did the customer pay twice? The saved subscription alone cannot tell you.

Run [the replay tests](Billing.Tests/ReplayTests.cs) with PostgreSQL up:

```bash
dotnet test --project Billing.Tests --filter-class Billing.Tests.ReplayTests
```

Each case starts twice with the same subscription, payment ID and clock in a fresh database. The [host check](../../docs/guide/integration/README.md#158-check-a-host-against-its-rules) compares the saved subscription and events with the rules. The test also checks the HTTP response, pending events and calls to the provider and broker.

| Failure | Before recovery | After recovery |
| --- | --- | --- |
| The payment reply never arrives | The subscription stays in `PaymentPending`. The payment request stays in the outbox. | Two attempts with the same ID produce one charge. The subscription becomes active. |
| PostgreSQL refuses the cancellation | The API returns 500. The subscription stays active and no cancellation event exists. | The next request returns 200 with the saved cancellation. One event awaits publication. |
| The broker refuses the cancellation event | The cancellation still stands. The event stays in the outbox. | The broker receives the same event ID and the outbox has no pending event. |

After a timeout or broker failure, a fresh worker uses the same database and provider. The test advances the clock to 59 seconds, then to one minute. Only the second round can retry. This simulates a restart after the worker saves the retry time. It does not kill a process mid-transaction.

The test provider keeps the first answer for each payment ID across retries. Check that assumption and the retention period with your provider. The test cannot establish how an external service behaves. A client that changes the ID on retry produces this first difference:

```text
Retry payment: expected 1 charge [p-1], got 2 charges [p-1, p-2].
```

For another application, reuse the controlled clock, a fresh database per run and the comparison after each step. Choose the failure points and the record of external effects for your own host.

## Use it for your application

1. Copy this folder. Copy `Directory.Build.props` and `Directory.Packages.props` from the folder above into the copy. They hold the target framework and the package versions.
2. Replace the modules in `Billing`. Keep the folder a library of its own, because `trulic compile` and the tests need nothing else.
3. Keep `BillingDb.DecideAsync`, `SubscriptionCommands`, `Outbox` and the restoring half of `Rows.cs`. They hold few names of this domain.
4. Replace `SandboxPaymentProvider` and `LogPublisher`. Give their clients a short timeout, because the worker sends one event at a time. A payment provider often answers later, through a webhook. The webhook then runs `ConfirmPayment` or `RejectPayment`.
5. Apply the migrations when you deploy. The API applies them itself in development only.

The [usage guide](../../docs/guide/integration/README.md#15-boundary-patterns) explains the patterns one at a time.
