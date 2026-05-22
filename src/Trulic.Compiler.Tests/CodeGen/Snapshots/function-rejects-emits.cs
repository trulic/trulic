// ==========================================================================
// OrderEvent.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Runtime;

namespace Snapshot.Events;

/// <remarks>
/// <para><strong>Variants:</strong></para>
/// <list type="bullet">
///   <item><description><c>OrderConfirmed(OrderId: string)</c></description></item>
/// </list>
/// </remarks>
public abstract record OrderEvent : IDomainEvent
{
    private OrderEvent() { }

    public sealed record OrderConfirmed_(string OrderId) : OrderEvent;

    public static OrderEvent OrderConfirmed(string orderId) => new OrderConfirmed_(orderId);
}

// ==========================================================================
// OrderError.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Runtime;

namespace Snapshot.Events;

/// <remarks>
/// <para><strong>Variants:</strong></para>
/// <list type="bullet">
///   <item><description><c>AlreadyConfirmed</c></description></item>
/// </list>
/// </remarks>
public abstract record OrderError
{
    private OrderError() { }

    public sealed record AlreadyConfirmed_() : OrderError;

    public static readonly OrderError AlreadyConfirmed = new AlreadyConfirmed_();
}

// ==========================================================================
// EventsFunctions.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Runtime;

namespace Snapshot.Events;

public static class EventsFunctions
{
    /// <remarks>
    /// <para><strong>Verified behavior:</strong></para>
    /// <list type="bullet">
    ///   <item><description>confirms a draft order: (&quot;ORD-1&quot;, true) == &quot;ORD-1&quot; emits [OrderEvent.OrderConfirmed { OrderId: &quot;ORD-1&quot; }]</description></item>
    ///   <item><description>rejects an already-confirmed order: (&quot;ORD-1&quot;, false) rejects OrderError.AlreadyConfirmed</description></item>
    /// </list>
    /// </remarks>
    public static Result<DomainOutcome<string>, OrderError> Confirm(string orderId, bool isDraft)
    {
        var __intents = new List<IDomainIntent>();
        if (!(isDraft))
        {
            return Result.Error<DomainOutcome<string>, OrderError>(OrderError.AlreadyConfirmed);
        }
        Result<string, OrderError> __Inner()
        {
            __intents.Add(OrderEvent.OrderConfirmed(orderId));
            return Result.Ok<string, OrderError>(orderId);
        }

        var __result = __Inner();
        return __result.IsOk
            ? Result.Ok<DomainOutcome<string>, OrderError>(new DomainOutcome<string>(__result.Value, __intents))
            : Result.Error<DomainOutcome<string>, OrderError>(__result.Error);
    }

}
