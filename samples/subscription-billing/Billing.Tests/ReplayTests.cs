using System.Text.Json;
using System.Text.Json.Nodes;
using Billing.Api;
using Billing.Customers;
using Billing.Plans;
using Billing.Subscriptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Trulic.HostTesting;
using Xunit;
using static Billing.Subscriptions.Subscription;
using static Billing.Tests.HostCheckTests;

namespace Billing.Tests;

public sealed class ReplayTests
{
    public enum Failure { LostReply, CancellationWrite, Publication }

    private static readonly Subscription Start = SubscriptionExamples.New;
    private static readonly PaymentId Payment = (PaymentId)"p-1";

    [Theory]
    [InlineData(Failure.LostReply)]
    [InlineData(Failure.CancellationWrite)]
    [InlineData(Failure.Publication)]
    public async Task Recovery_RepeatsFromTheSameStart(Failure failure)
    {
        var first = await RunAsync(failure);
        var replay = await RunAsync(failure);

        Assert.Equal("1 charge [p-1]", first[^1].Charges);
        Assert.Equal(failure == Failure.LostReply ? "p-1, p-1" : "p-1", first[^1].Attempts);
        Assert.Null(FirstDifference(first, replay));
    }

    [Fact]
    public async Task ANewPaymentIdOnRetry_ChargesTwice()
    {
        var first = await RunAsync(Failure.LostReply);
        var replay = await RunAsync(Failure.LostReply, changeId: true);

        Assert.Equal("Retry payment: expected 1 charge [p-1], got 2 charges [p-1, p-2].", FirstDifference(first, replay));
    }

    private static async Task<List<Frame>> RunAsync(Failure failure, bool changeId = false)
    {
        await using var host = new BillingHost { PaymentClient = provider => changeId ? new BrokenClient(provider) : provider };
        using var trial = new Trial(host, failure);
        var start = host.Clock.GetUtcNow();
        var due = start.AddDays(14);
        var confirm = failure == Failure.LostReply ? due.AddMinutes(1) : due;
        var steps = new HostCase<Subscription, At>(failure.ToString(), Start, [
            new(start, new Command.StartTrial(TimeSpan.FromDays(14))),
            new(due, new Command.RequestPayment(Payment)),
            new(confirm, new Command.ConfirmPayment(Payment)),
            new(due.AddDays(1), new Command.Cancel()),
        ]);
        await HostCheck.RunAsync(trial, (state, step) => SubscriptionTransitions.Apply(state, step.Command, step.Time), [steps]);
        await trial.PublishAsync();
        Assert.All(host.Payments.Attempts, attempt => Assert.Equal(Start.Price, attempt.Amount));
        Assert.All(host.Payments.Charges, charge => Assert.Equal(Start.Price, charge.Amount));
        return trial.Frames;
    }

    private sealed class BrokenClient(IPaymentProvider provider) : IPaymentProvider
    {
        private bool _retry;

        public Task<bool> AcceptsAsync(PaymentToken token) => provider.AcceptsAsync(token);

        public Task<bool> ChargeAsync(PaymentId payment, PaymentToken token, Money amount)
        {
            var id = _retry ? (PaymentId)"p-2" : payment;
            _retry = true;
            return provider.ChargeAsync(id, token, amount);
        }
    }

    private sealed record Frame(string Step, DateTimeOffset Time, string Response, string State, string Events,
        string Delivery, string Publications, string Attempts, string Charges);

    private static string? FirstDifference(List<Frame> first, List<Frame> replay)
    {
        foreach (var (expected, actual) in first.Zip(replay))
        {
            if (expected.Charges != actual.Charges)
                return $"{expected.Step}: expected {expected.Charges}, got {actual.Charges}.";
            if (expected != actual) return $"{expected.Step}: expected {expected}, got {actual}.";
        }
        return first.Count == replay.Count ? null : $"Step {Math.Min(first.Count, replay.Count) + 1} is missing from one run.";
    }

    private sealed class Trial(BillingHost host, Failure failure) : IHostUnderTest<Subscription, At>, IDisposable
    {
        private readonly Application _application = new(host);
        private BillingWorker? _restarted;
        private BillingWorker Worker => _restarted ?? host.Worker;
        public void Dispose() => _restarted?.Dispose();

        public List<Frame> Frames { get; } = [];

        public Task ResetAsync(Subscription start) => _application.ResetAsync(start);
        public Task<HostObservation<Subscription>> ObserveAsync() => _application.ObserveAsync();

        public async Task<HostAnswer> RunStepAsync(At step)
        {
            if (step.Command is Command.ConfirmPayment) return await PayAsync(step);
            if (step.Command is Command.Cancel) return await CancelAsync(step);

            var answer = await _application.RunStepAsync(step);
            await RecordAsync(step.Command.GetType().Name, step.Command is Command.RequestPayment ? 1 : 0);
            return answer;
        }

        private async Task<HostAnswer> PayAsync(At step)
        {
            if (failure == Failure.LostReply)
            {
                host.Payments.LoseNextReply = true;
                await Worker.RunAsync();
                Assert.Equal([(Payment, Start.Price)], host.Payments.Attempts);
                Assert.Equal([(Payment, Start.Price)], host.Payments.Charges);
                await RetryAsync("Lost reply");
            }
            else await Worker.RunAsync();
            Assert.Equal(step.Time, host.Clock.GetUtcNow());
            await RecordAsync(failure == Failure.LostReply ? "Retry payment" : "Payment", pending: 0);
            // The worker has no command response. The host check still compares the saved subscription and events.
            return HostAnswer.NotExposed;
        }

        private async Task<HostAnswer> CancelAsync(At step)
        {
            host.Clock.Set(step.Time);
            var path = $"/subscriptions/{Start.Id.Value}/cancel";
            if (failure == Failure.CancellationWrite)
            {
                await host.InDbAsync(db => db.Database.ExecuteSqlRawAsync("""
                    ALTER TABLE "Subscriptions" ADD CONSTRAINT refuse_cancel CHECK ("StatusName" <> 'Cancelled')
                    """));
                var failed = await host.SendAsync("POST", path);
                Assert.Equal(500, failed.Status);
                Assert.Equal(500, (int?)failed.Body!["status"]);
                var before = Frames[^1];
                var after = await RecordAsync("Failed cancellation", 0, $"{failed.Status} {failed.Body["title"]}");
                Assert.Equal(before.State, after.State);
                Assert.Equal(before.Events, after.Events);
                Assert.Equal(before.Delivery, after.Delivery);
                await host.InDbAsync(db => db.Database.ExecuteSqlRawAsync("""
                    ALTER TABLE "Subscriptions" DROP CONSTRAINT refuse_cancel
                    """));
            }
            var (status, body) = await host.SendAsync("POST", path);
            Assert.Equal(200, status);
            var cancelled = await RecordAsync("Cancellation", 1, $"{status} {body}");
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(cancelled.State), body));
            return HostAnswer.Accepted;
        }

        public async Task PublishAsync()
        {
            if (failure == Failure.Publication)
            {
                host.Publisher.IsDown = true;
                await Worker.RunAsync();
                host.Publisher.IsDown = false;
                await RetryAsync("Failed publication");
            }
            else await Worker.RunAsync();
            var before = Frames[^1];
            var sent = await RecordAsync("Published cancellation", 0);
            Assert.Equal(before.State, sent.State);
            Assert.Equal(before.Events, sent.Events);
            var ids = await host.InDbAsync(db => db.Events.OrderBy(row => row.Id).Select(row => row.Id).ToArrayAsync());
            Assert.Equal(failure == Failure.Publication ? [.. ids, ids[^1]] : ids, host.Publisher.Attempts);
        }

        private async Task RetryAsync(string step)
        {
            var before = Frames[^1];
            var failed = await RecordAsync(step, 1, retryAt: host.Clock.GetUtcNow().AddMinutes(1));
            Assert.Equal(before.State, failed.State);
            Assert.Equal(before.Events, failed.Events);
            _restarted = ActivatorUtilities.CreateInstance<BillingWorker>(host.Services);
            host.Clock.Pass(seconds: 59);
            await Worker.RunAsync();
            var early = await RecordAsync("Before retry", 1, retryAt: host.Clock.GetUtcNow().AddSeconds(1));
            Assert.Equal(failed with { Step = early.Step, Time = early.Time }, early);
            host.Clock.Pass(seconds: 1);
            await Worker.RunAsync();
        }

        private async Task<Frame> RecordAsync(string step, int pending, string response = "", DateTimeOffset? retryAt = null)
        {
            var state = await host.InDbAsync(async db => (await db.Subscriptions.SingleAsync()).Restore());
            var events = await host.InDbAsync(db => db.Events.OrderBy(row => row.Id).ToListAsync());
            var sent = events.Where(row => row.SentAt is not null).ToList();
            Assert.Equal(pending, events.Count - sent.Count);
            Assert.All(events.Skip(sent.Count), row =>
            {
                Assert.Null(row.SentAt);
                Assert.Equal(retryAt, row.RetryAt);
            });
            Assert.Equal(sent.Select(row => row.Restore()), host.Publisher.Published);
            var charges = host.Payments.Charges;
            var frame = new Frame(step, host.Clock.GetUtcNow(), response, JsonSerializer.Serialize(state),
                JsonSerializer.Serialize(events.Select(row => new { row.Id, row.Event })),
                JsonSerializer.Serialize(events.Select(row => new { row.SentAt, row.RetryAt })),
                string.Join(", ", host.Publisher.Attempts), string.Join(", ", host.Payments.Attempts.Select(a => a.Payment.Value)),
                $"{charges.Count} {(charges.Count == 1 ? "charge" : "charges")} [{string.Join(", ", charges.Select(c => c.Payment.Value))}]");
            Frames.Add(frame);
            return frame;
        }
    }
}
