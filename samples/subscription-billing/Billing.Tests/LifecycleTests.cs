using Billing.Api;
using Billing.Subscriptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Billing.Tests;

/// <summary>What the host adds to the rules: the schedule, the events and the payments. The rules have their own rows.</summary>
public sealed class LifecycleTests : IAsyncDisposable
{
    private readonly BillingHost _host = new();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task ATrialEndsWithAPayment_AndEachPeriodWithTheNext()
    {
        var id = await _host.SubscribeAsync("team");
        await _host.Worker.RunAsync();
        Assert.Equal("""{"$type":"Trial","endsAt":"2026-01-31T00:00:00Z"}""", await StatusAsync(id));
        Assert.Empty(_host.Payments.Charges);

        _host.Clock.Pass(days: 30);
        await _host.Worker.RunAsync();
        await _host.Worker.RunAsync();
        Assert.Equal("""{"$type":"Active","paidUntil":"2027-01-31T00:00:00Z"}""", await StatusAsync(id));
        Assert.Equal(300.00m, Assert.Single(_host.Payments.Charges).Amount.Value.ToDecimalExact());
        Assert.Equal("""{"activeSubscribers":1,"monthlyRevenue":25,"churnRate":0}""", await ReportAsync());

        _host.Clock.Pass(days: 365);
        await _host.Worker.RunAsync();
        Assert.Equal("""{"$type":"Active","paidUntil":"2028-01-31T00:00:00Z"}""", await StatusAsync(id));
        Assert.Equal(
            ["PaymentRequested", "SubscriptionActivated", "PaymentRequested", "SubscriptionRenewed"],
            (await _host.EventsAsync()).Select(each => each.GetType().Name));
    }

    [Fact]
    public async Task FourFailedPayments_EndTheSubscription()
    {
        var id = await _host.SubscribeAsync();
        _host.Clock.Pass(days: 14);
        await _host.Worker.RunAsync();

        _host.Payments.Approves = false;
        _host.Clock.Pass(days: 30);
        foreach (var days in new[] { 1, 3, 5, 7 })
        {
            await _host.Worker.RunAsync();
            _host.Clock.Pass(days);
        }
        Assert.Equal("""{"$type":"FinalNotice","cancelAt":"2026-03-02T00:00:00Z"}""", await StatusAsync(id));
        Assert.Equal(5, _host.Payments.Attempts.Select(attempt => attempt.Payment).Distinct().Count());
        Assert.Single(_host.Payments.Charges);

        await _host.Worker.RunAsync();
        Assert.Equal("""{"$type":"Cancelled","reason":"Unpaid","at":"2026-03-02T00:00:00Z"}""", await StatusAsync(id));
        Assert.Equal("""{"activeSubscribers":0,"monthlyRevenue":0,"churnRate":1}""", await ReportAsync());
    }

    /// <summary>The scheduler picked the subscription, and then the customer cancelled it.</summary>
    [Fact]
    public async Task ARenewalThatArrivesAfterACancellation_DoesNothing()
    {
        var id = await _host.SubscribeAsync();
        _host.Clock.Pass(days: 14);
        await _host.Worker.RunAsync();
        _host.Clock.Pass(days: 30);
        Assert.Equal([id], await _host.Worker.FindDueAsync());

        Assert.Equal(200, (await _host.SendAsync("POST", $"/subscriptions/{id.Value}/cancel")).Status);
        Assert.Equal("""{"$type":"Cancelled","reason":"Requested","at":"2026-02-14T00:00:00Z"}""", await StatusAsync(id));

        await _host.Worker.RunStepAsync(id);
        await _host.Worker.SendEventsAsync();
        Assert.Equal("""{"$type":"Cancelled","reason":"Requested","at":"2026-02-14T00:00:00Z"}""", await StatusAsync(id));
        Assert.Single(_host.Payments.Charges);
        Assert.Equal(
            ["PaymentRequested", "SubscriptionActivated", "SubscriptionCancelled"],
            (await _host.EventsAsync()).Select(each => each.GetType().Name));
    }

    [Fact]
    public async Task ManyWorkers_RequestOnePayment()
    {
        var id = await _host.SubscribeAsync();
        _host.Clock.Pass(days: 14);

        await Task.WhenAll(Enumerable.Repeat(id, 8).Select(_host.Worker.RunStepAsync));

        Assert.IsType<BillingEvent.Variants.PaymentRequested>(Assert.Single(await _host.EventsAsync()));
    }

    /// <summary>The provider accepted the charge, but the broker refused the event. The next round repeats it under the same ID.</summary>
    [Fact]
    public async Task AnEventThatFailed_GoesOutAgain()
    {
        var id = await _host.SubscribeAsync();
        _host.Clock.Pass(days: 14);
        _host.Publisher.IsDown = true;
        await _host.Worker.RunStepAsync(id);
        await _host.Worker.SendEventsAsync();
        Assert.StartsWith("""{"$type":"PaymentPending",""", await StatusAsync(id));

        _host.Publisher.IsDown = false;
        _host.Clock.Pass(seconds: 60);
        await _host.Worker.SendEventsAsync();
        Assert.StartsWith("""{"$type":"Active",""", await StatusAsync(id));
        Assert.Equal(2, _host.Payments.Attempts.Count);
        Assert.Equal(Assert.Single(_host.Payments.Charges), Assert.Single(_host.Payments.Attempts.Distinct()));
    }

    /// <summary>The first silent card can go out again before the second one gives up.</summary>
    [Fact]
    public async Task EventsThatFail_StopNoOtherSubscription()
    {
        var silent = new[] { await _host.SubscribeAsync(name: "silent1"), await _host.SubscribeAsync(name: "silent2") };
        var invalid = await _host.SubscribeAsync(name: "invalid");
        var healthy = await _host.SubscribeAsync(name: "healthy");
        await _host.InDbAsync(db => db.Database.ExecuteSqlAsync($"""UPDATE "Customers" SET "PaymentToken" = 'old' WHERE "Name" = 'invalid'"""));
        _host.Payments.SilentCards.UnionWith(["tok_silent1", "tok_silent2"]);
        _host.Clock.Pass(days: 14);

        await _host.Worker.RunAsync().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.StartsWith("""{"$type":"Active",""", await StatusAsync(healthy));
        foreach (var id in silent.Append(invalid)) Assert.StartsWith("""{"$type":"PaymentPending",""", await StatusAsync(id));

        _host.Payments.SilentCards.Clear();
        _host.Clock.Pass(seconds: 60);
        await _host.Worker.RunAsync();
        foreach (var id in silent) Assert.StartsWith("""{"$type":"Active",""", await StatusAsync(id));
        Assert.Equal(3, _host.Payments.Charges.Count);
    }

    [Fact]
    public async Task ManySenders_ChargeOnce_AndKeepTheOrderOfASubscription()
    {
        var id = await _host.SubscribeAsync();
        _host.Clock.Pass(days: 14);
        await _host.Worker.RunStepAsync(id);
        // The answer of the provider comes first, through a webhook, and then the customer cancels.
        var requested = Assert.IsType<BillingEvent.Variants.PaymentRequested>(Assert.Single(await _host.EventsAsync()));
        await using (var scope = _host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<SubscriptionCommands>().RunAsync(id, new Subscription.Command.ConfirmPayment(requested.Payment));
        Assert.Equal(200, (await _host.SendAsync("POST", $"/subscriptions/{id.Value}/cancel")).Status);

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => _host.Worker.SendEventsAsync()));

        Assert.Single(_host.Payments.Attempts);
        Assert.Single(_host.Payments.Charges);
        Assert.Equal(["PaymentRequested", "SubscriptionActivated", "SubscriptionCancelled"], _host.Publisher.Published.Select(each => each.GetType().Name));
    }

    private async Task<string> StatusAsync(SubscriptionId id) => (await _host.SendAsync("GET", $"/subscriptions/{id.Value}")).Body!["status"]!.ToJsonString();

    private async Task<string> ReportAsync() => (await _host.SendAsync("GET", "/reports")).Body!.ToJsonString();
}
