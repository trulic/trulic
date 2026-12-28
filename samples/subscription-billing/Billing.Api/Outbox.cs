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

/// <summary>Sends the saved events. Those of one subscription go out in their order.</summary>
public sealed class Outbox(
    BillingDb db, SubscriptionCommands subscriptions, IPaymentProvider provider, IEventPublisher publisher, TimeProvider clock, ILogger<Outbox> log)
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Takes the oldest event that could go out when the round started, and returns false when there is none. A failure
    /// moves an event to a later round. When the process stops before the commit, the event stays and goes out again.
    /// </summary>
    public async Task<bool> SendNextAsync(DateTimeOffset roundStart)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        // An event waits for the earlier ones of its subscription only. A second instance skips an event that is locked.
        var next = await db.Events
            .FromSql($"""
                SELECT * FROM "Events" AS next
                WHERE "SentAt" IS NULL AND ("RetryAt" IS NULL OR "RetryAt" <= {roundStart}) AND NOT EXISTS (
                    SELECT 1 FROM "Events" AS earlier
                    WHERE earlier."SubscriptionId" = next."SubscriptionId" AND earlier."SentAt" IS NULL AND earlier."Id" < next."Id")
                ORDER BY "Id" LIMIT 1 FOR UPDATE SKIP LOCKED
                """)
            .AsNoTracking().SingleOrDefaultAsync();
        if (next is null) return false;

        await transaction.CreateSavepointAsync("taken");
        try
        {
            await SendAsync(next);
            await db.Events.Where(row => row.Id == next.Id).ExecuteUpdateAsync(row => row.SetProperty(each => each.SentAt, clock.GetUtcNow()));
        }
        catch (Exception error)
        {
            log.LogError(error, "Could not send event {Id}. It goes out again after {Delay}.", next.Id, RetryDelay);
            await transaction.RollbackToSavepointAsync("taken");
            await db.Events.Where(row => row.Id == next.Id).ExecuteUpdateAsync(row => row.SetProperty(each => each.RetryAt, clock.GetUtcNow() + RetryDelay));
        }
        await transaction.CommitAsync();
        return true;
    }

    private async Task SendAsync(EventRow row)
    {
        var value = row.Restore();
        if (value is BillingEvent.Variants.PaymentRequested request) await ChargeAsync(request);
        await publisher.PublishAsync(row.Id, value);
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
