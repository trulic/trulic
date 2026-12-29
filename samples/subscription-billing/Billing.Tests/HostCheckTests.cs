using Billing.Api;
using Billing.Api.Data;
using Billing.Customers;
using Billing.Subscriptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Trulic.HostTesting;
using Xunit;
using static Billing.Subscriptions.Subscription;

namespace Billing.Tests;

/// <summary>Runs the same steps against the rules and the application, and compares what each one has after a step.</summary>
public sealed class HostCheckTests : IAsyncDisposable
{
    private static readonly PaymentId First = (PaymentId)"p-1";
    private static readonly PaymentId Second = (PaymentId)"p-2";

    private static readonly HostCase<Subscription, At>[] Cases =
    [
        new("a cancellation, and then a renewal", SubscriptionExamples.New,
        [
            Day(1, new Command.StartTrial(TimeSpan.FromDays(14))),
            Day(14, new Command.RequestPayment(First)),
            Day(15, new Command.RequestPayment(First)),
            Day(15, new Command.ConfirmPayment(Second)),
            Day(15, new Command.ConfirmPayment(First)),
            Day(20, new Command.Cancel()),
            Day(45, new Command.RequestPayment(Second)),
        ]),
        new("a cancellation during a payment", SubscriptionExamples.New,
        [
            Day(1, new Command.StartTrial(TimeSpan.FromDays(14))),
            Day(15, new Command.RequestPayment(First)),
            Day(15, new Command.Cancel()),
            Day(15, new Command.RejectPayment(First)),
            Day(16, new Command.Cancel()),
        ]),
    ];

    private readonly BillingHost _host = new();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task TheApplication_DoesWhatTheRulesSay()
    {
        var report = await CheckAsync();

        TestContext.Current.TestOutputHelper?.WriteLine(report.ToString());
    }

    /// <summary>The customer reads that the subscription is cancelled, but the row stays active and the next renewal charges the card.</summary>
    [Fact]
    public async Task ACancellationThatIsNotSaved_IsFoundAtItsStep()
    {
        await _host.InDbAsync(db => db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION keep_status() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN NEW."Status" := OLD."Status"; RETURN NEW; END';
            CREATE TRIGGER lose_cancellation BEFORE UPDATE ON "Subscriptions" FOR EACH ROW
                WHEN (NEW."Status"->>'$type' = 'Cancelled') EXECUTE FUNCTION keep_status();
            """));

        var failure = await Assert.ThrowsAsync<HostCheckException>(CheckAsync);

        Assert.Contains("""
              6. At { Time: 2026-01-20T00:00:00.0000000+00:00, Command: Cancel }: accepted. The host differs:
                 Status: the rule has Cancelled { Reason: Requested, At: 2026-01-20T00:00:00.0000000+00:00 }, the host has Active(2026-02-14T00:00:00.0000000+00:00)
              Not run: 7. At { Time: 2026-02-14T00:00:00.0000000+00:00, Command: RequestPayment("p-2") }
            """, failure.Message);
    }

    private Task<HostReport> CheckAsync() => HostCheck.RunAsync(
        new Application(_host), (subscription, step) => SubscriptionTransitions.Apply(subscription, step.Command, step.Time), Cases);

    private static At Day(int day, Command command) => new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddDays(day - 1), command);

    internal sealed record At(DateTimeOffset Time, Command Command);

    internal sealed class Application(BillingHost host) : IHostUnderTest<Subscription, At>
    {
        public Task ResetAsync(Subscription start) => host.InDbAsync(async db =>
        {
            await db.Events.ExecuteDeleteAsync();
            await db.Subscriptions.ExecuteDeleteAsync();
            await db.Customers.ExecuteDeleteAsync();
            db.Customers.Add(CustomerRow.From(CustomerExamples.Ada));
            db.Subscriptions.Add(SubscriptionRow.From(start));
            return await db.SaveChangesAsync();
        });

        public async Task<HostAnswer> RunStepAsync(At step)
        {
            host.Clock.Set(step.Time);
            var id = SubscriptionExamples.New.Id;
            if (step.Command is Command.Cancel)
            {
                var (status, body) = await host.SendAsync("POST", $"/subscriptions/{id.Value}/cancel");
                return status switch
                {
                    200 => HostAnswer.Accepted,
                    409 => HostAnswer.Rejected(body!["title"]!.GetValue<string>()),
                    _ => throw new HttpRequestException($"The status is {status}."),
                };
            }

            // The scheduler and the payment provider run the other commands, without a request.
            await using var scope = host.Services.CreateAsyncScope();
            var decision = await scope.ServiceProvider.GetRequiredService<SubscriptionCommands>().RunAsync(id, step.Command);
            return decision!.Value.Match(_ => HostAnswer.Accepted, HostAnswer.Rejected);
        }

        public async Task<HostObservation<Subscription>> ObserveAsync() =>
            new(await host.InDbAsync(async db => (await db.Subscriptions.SingleOrDefaultAsync())?.Restore()), await host.EventsAsync());
    }
}
