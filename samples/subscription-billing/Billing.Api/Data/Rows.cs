using System.Text.Json;
using Billing.Customers;
using Billing.Plans;
using Billing.Subscriptions;
using Trulic.Runtime;

namespace Billing.Api.Data;

// A row holds texts and numbers. It becomes a value of the rules only through a DomainRestorer, which accepts each valid
// state and runs each check. A row that an older version or a person changed cannot bring an invalid value back.

public sealed class PlanRow
{
    public required string Id { get; init; }
    public required decimal Price { get; init; }
    public required string Cycle { get; init; }
    public required TimeSpan Trial { get; init; }
    public required bool IsOffered { get; init; }

    public Plan Restore() => Rows.Restore<Plan>(Id, new()
    {
        ["id"] = Id,
        ["price"] = Price,
        ["cycle"] = Cycle,
        ["trial"] = Trial,
        ["isOffered"] = IsOffered,
    });
}

public sealed class CustomerRow
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string Email { get; init; }
    public required string PaymentToken { get; init; }

    public static CustomerRow From(Customer customer) => new()
    {
        Id = customer.Id,
        Name = customer.Name,
        Email = customer.Email,
        PaymentToken = customer.PaymentToken,
    };

    public Customer Restore() => Rows.Restore<Customer>(Id, new()
    {
        ["id"] = Id,
        ["name"] = Name,
        ["email"] = Email,
        ["paymentToken"] = PaymentToken,
    });
}

public sealed class SubscriptionRow
{
    public required Guid Id { get; init; }
    public required Guid CustomerId { get; init; }
    public required string PlanId { get; init; }
    public required decimal Price { get; init; }
    public required string Cycle { get; init; }
    public bool HasPaid { get; private set; }

    /// <summary>The state with its data, such as <c>{"$type":"Active","paidUntil":"2026-03-01T00:00:00Z"}</c>.</summary>
    public string Status { get; private set; } = "";

    /// <summary>The name of the state, which PostgreSQL reads from <see cref="Status"/> for queries.</summary>
    public string StatusName { get; private set; } = "";

    public const string Cancelled = nameof(SubscriptionStatus.Variants.Cancelled);

    /// <summary>When the scheduler must look at the row. The rules compute it, and the query needs a column.</summary>
    public DateTimeOffset? DueAt { get; private set; }

    /// <summary>PostgreSQL changes it with each write, so a write on an old copy fails.</summary>
    public uint Version { get; private set; }

    public static SubscriptionRow From(Subscription subscription)
    {
        var row = new SubscriptionRow
        {
            Id = subscription.Id,
            CustomerId = subscription.CustomerId,
            PlanId = subscription.PlanId,
            Price = subscription.Price.Value.ToDecimalExact(),
            Cycle = BillingCycleBoundary.Format(subscription.Cycle),
        };
        row.Update(subscription);
        return row;
    }

    public void Update(Subscription subscription)
    {
        HasPaid = subscription.HasPaid;
        Status = JsonSerializer.Serialize(subscription.Status);
        DueAt = subscription.NextStepOf().Match(step => step.DueAt, () => (DateTimeOffset?)null);
    }

    public Subscription Restore()
    {
        using var status = JsonDocument.Parse(Status);
        return Rows.Restore<Subscription>(Id, new()
        {
            ["id"] = Id,
            ["customerId"] = CustomerId,
            ["planId"] = PlanId,
            ["price"] = Price,
            ["cycle"] = Cycle,
            ["hasPaid"] = HasPaid,
            ["status"] = status.RootElement,
        });
    }
}

/// <summary>An event that the rules returned. It is saved with the new state and sent later.</summary>
public sealed class EventRow
{
    public long Id { get; private init; }
    public required Guid SubscriptionId { get; init; }
    public required string Event { get; init; }
    public DateTimeOffset? SentAt { get; init; }

    /// <summary>When the event can go out again after a failure.</summary>
    public DateTimeOffset? RetryAt { get; init; }

    public static EventRow From(SubscriptionId subscription, BillingEvent value) => new() { SubscriptionId = subscription, Event = JsonSerializer.Serialize(value) };

    public BillingEvent Restore() => JsonSerializer.Deserialize<BillingEvent>(Event)!;
}

/// <summary>A saved row that fails a check of the current rules. It names each path and code, and no value.</summary>
public sealed class InvalidRowException(string type, object id, IReadOnlyList<ParseError> errors)
    : Exception($"{type} {id} is not valid: {string.Join(", ", errors.Select(error => $"{error.Path} {error.Code}"))}")
{
    public IReadOnlyList<ParseError> Errors { get; } = errors;
}

internal static class Rows
{
    private static readonly DomainRestorer Restorer = new();

    public static T Restore<T>(object id, Dictionary<string, object?> row)
    {
        var restored = Restorer.Restore<T>(row);
        return restored.IsSuccess ? restored.Value : throw new InvalidRowException(typeof(T).Name, id, restored.Errors);
    }
}
