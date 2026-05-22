// ==========================================================================
// LineItem.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Runtime;

namespace Snapshot.Examples;

/// <remarks>
/// <para><strong>Examples:</strong></para>
/// <list type="bullet">
///   <item><description><c>Standard</c></description></item>
/// </list>
/// </remarks>
public sealed record LineItem(
    string Sku,
    int Quantity)
{
    /// <summary>Example: Standard</summary>
    public static readonly LineItem Standard = new(
        Sku: "WIDGET-001",
        Quantity: 2
    );

}
