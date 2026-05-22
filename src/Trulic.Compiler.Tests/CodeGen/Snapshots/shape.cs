// ==========================================================================
// Product.g.cs
// ==========================================================================
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Runtime;

namespace Snapshot.Shapes;

public sealed record Product(
    string Name,
    decimal Price,
    Option<decimal> Discount,
    TrulicList<string> Tags,
    TrulicMap<string, string> Attributes)
{
}
