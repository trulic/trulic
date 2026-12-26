using Billing.Api.Data;
using Billing.Subscriptions;
using Microsoft.EntityFrameworkCore;

namespace Billing.Api;

public interface IEventPublisher
{
    /// <summary>Sends an event to other systems. The same ID can come twice, so a receiver keeps the IDs that it has read.</summary>
    Task PublishAsync(long id, BillingEvent value);
}

public sealed class LogPublisher(ILogger<LogPublisher> log) : IEventPublisher
{
    public Task PublishAsync(long id, BillingEvent value)
    {
        log.LogInformation("Event {Id}: {Event}", id, value);
        return Task.CompletedTask;
    }
}

/// <summary>Sends the saved events in their order.</summary>
public sealed class Outbox(BillingDb db, SubscriptionCommands subscriptions, IPaymentProvider provider, IEventPublisher publisher, TimeProvider clock)
{
    /// <summary>
    /// Sends the oldest event that nobody sent. When the process stops before the commit, the event stays and goes out
    /// again.
    /// </summary>
    public async Task<bool> SendNextAsync()
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        // The lock makes a second instance wait, so the order stays.
        var next = await db.Events
            .FromSql($"""SELECT * FROM "Events" WHERE "SentAt" IS NULL ORDER BY "Id" LIMIT 1 FOR UPDATE""")
            .AsNoTracking().SingleOrDefaultAsync();
        if (next is null) return false;

        var value = next.Restore();
        if (value is BillingEvent.Variants.PaymentRequested request) await ChargeAsync(request);
        await publisher.PublishAsync(next.Id, value);

        await db.Events.Where(row => row.Id == next.Id).ExecuteUpdateAsync(row => row.SetProperty(each => each.SentAt, clock.GetUtcNow()));
        await transaction.CommitAsync();
        return true;
    }

    /// <summary>A real provider often answers later with a call to a webhook. The webhook then runs the command.</summary>
    private async Task ChargeAsync(BillingEvent.Variants.PaymentRequested request)
    {
        var customer = await db.Subscriptions.Where(row => row.Id == request.Subscription.Value)
            .Join(db.Customers, row => row.CustomerId, row => row.Id, (_, row) => row).AsNoTracking().SingleAsync();
        var isPaid = await provider.ChargeAsync(request.Payment, customer.Restore().PaymentToken, request.Amount);
        // The rules refuse an answer that the subscription already has, and nothing changes.
        await subscriptions.RunAsync(request.Subscription, isPaid
            ? new Subscription.Command.ConfirmPayment(request.Payment)
            : new Subscription.Command.RejectPayment(request.Payment));
    }
}
