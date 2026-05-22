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
///   <item><description><c>ItemAdded(Sku: string, Quantity: int)</c></description></item>
/// </list>
/// </remarks>
public abstract record OrderEvent : IDomainEvent
{
    private OrderEvent() { }

    public sealed record ItemAdded_(string Sku, int Quantity) : OrderEvent;

    public static OrderEvent ItemAdded(string sku, int quantity) => new ItemAdded_(sku, quantity);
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
    ///   <item><description>adds an item: (&quot;SKU-1&quot;, 2) == &quot;SKU-1&quot; emits [OrderEvent.ItemAdded { Sku: &quot;SKU-1&quot;, Quantity: 2 }]</description></item>
    /// </list>
    /// </remarks>
    public static DomainOutcome<string> AddItem(string sku, int quantity)
    {
        var __intents = new List<IDomainIntent>();
        string __Inner()
        {
            __intents.Add(OrderEvent.ItemAdded(sku, quantity));
            return sku;
        }

        var __result = __Inner();
        return new DomainOutcome<string>(__result, __intents);
    }

}
