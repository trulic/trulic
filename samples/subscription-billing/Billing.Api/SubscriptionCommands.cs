using Billing.Api.Data;
using Billing.Subscriptions;
using Trulic.Runtime;

namespace Billing.Api;

using Decision = Result<DomainOutcome<Subscription>, TransitionRejection<SubscriptionStatus, BillingError>>;

/// <summary>Runs a command on a saved subscription. One transaction holds the new state and its events.</summary>
public sealed class SubscriptionCommands(BillingDb db, TimeProvider clock)
{
    /// <summary>Returns null when there is no such subscription.</summary>
    public Task<Decision?> RunAsync(SubscriptionId id, Subscription.Command command) => RunAsync(id, _ => command);

    /// <summary>
    /// Runs the step that the rules have planned for the subscription. A scheduler can deliver the same ID twice, or
    /// after a customer cancelled, because the step comes from the saved state and not from the message.
    /// </summary>
    public Task<Decision?> RunNextStepAsync(SubscriptionId id) => RunAsync(id, subscription =>
        subscription.NextStepOf().Match<Subscription.Command?>(
            step => step.Action switch
            {
                BillingAction.RequestPayment => new Subscription.Command.RequestPayment(PaymentId.Create(Guid.CreateVersion7().ToString()).Value),
                BillingAction.CancelUnpaid => new Subscription.Command.CancelUnpaid(),
                _ => throw new InvalidOperationException($"No command for {step.Action}."),
            },
            () => null));

    private Task<Decision?> RunAsync(SubscriptionId id, Func<Subscription, Subscription.Command?> choose) => db.DecideAsync<Decision?>(async () =>
    {
        if (await db.Subscriptions.FindAsync(id.Value) is not { } row) return null;
        var subscription = row.Restore();
        if (choose(subscription) is not { } command) return null;

        var decision = SubscriptionTransitions.Apply(subscription, command, clock.GetUtcNow());
        if (decision.IsOk)
        {
            row.Update(decision.Value.Result);
            db.Events.AddRange(decision.Value.Events.OfType<BillingEvent>().Select(each => EventRow.From(id, each)));
            await db.SaveChangesAsync();
        }
        return decision;
    });
}
