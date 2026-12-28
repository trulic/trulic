using Billing.Customers;
using Billing.Plans;
using Billing.Subscriptions;

namespace Billing.Api;

public interface IPaymentProvider
{
    Task<bool> AcceptsAsync(PaymentToken token);

    /// <summary>Charges the card. A second call with the same payment gives the first answer and no second charge.</summary>
    Task<bool> ChargeAsync(PaymentId payment, PaymentToken token, Money amount);
}

/// <summary>
/// Accepts each card except two. Replace it with the client of your payment provider, and give the client a short timeout:
/// the worker sends one event at a time.
/// </summary>
public sealed class SandboxPaymentProvider : IPaymentProvider
{
    public Task<bool> AcceptsAsync(PaymentToken token) => Task.FromResult(token.Value != "tok_unknown");

    public Task<bool> ChargeAsync(PaymentId payment, PaymentToken token, Money amount) => Task.FromResult(token.Value != "tok_declined");
}
