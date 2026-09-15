using System;
using System.Collections.Generic;
using System.Linq;

namespace Trulic.Runtime;

/// <summary>A host-supplied linguistic order for text.</summary>
public sealed class Collation
{
    private readonly IComparer<string> _comparer;

    private Collation(IComparer<string> comparer) => _comparer = comparer;

    /// <summary>The machine-independent Unicode code-point order.</summary>
    public static Collation Ordinal { get; } = new Collation(TrulicOrdering.ComparerOf<string>());

    /// <summary>Creates a collation from a host comparer.</summary>
    public static Collation From(IComparer<string> comparer)
    {
        if (comparer is null) throw new ArgumentNullException(nameof(comparer));
        return new Collation(comparer);
    }

    /// <summary>Resolves a BCP 47 collation identifier against the host ICU data.</summary>
    public static Collation For(string identifier)
    {
        if (identifier is null) throw new ArgumentNullException(nameof(identifier));
        return new Collation(HostIcu.Instance.Open(identifier));
    }

    internal IEnumerable<TSource> Apply<TSource>(
        IEnumerable<TSource> source,
        Func<TSource, string> keySelector) => source.OrderBy(keySelector, _comparer);
}
