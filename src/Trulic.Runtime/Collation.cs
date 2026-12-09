using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Runtime.Internal;

namespace Trulic.Runtime;

/// <summary>A host-supplied linguistic order for text.</summary>
public sealed class Collation : IDisposable
{
    private readonly IComparer<string> _comparer;
    private readonly IDisposable? _owned;
    private readonly bool _shared;
    private int _disposed;

    private Collation(IComparer<string> comparer, IDisposable? owned = null, bool shared = false)
    {
        _comparer = comparer;
        _owned = owned;
        _shared = shared;
    }

    /// <summary>The machine-independent Unicode code-point order.</summary>
    public static Collation Ordinal { get; } = new Collation(TrulicOrdering.ComparerOf<string>(), shared: true);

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
        var comparer = HostIcu.Instance.Open(identifier);
        return new Collation(comparer, (IDisposable)comparer);
    }

    internal static Collation CreateOwnedForTests(HostIcu.IDisposableComparer comparer) =>
        new Collation(comparer, comparer);

    internal IEnumerable<TSource> Apply<TSource>(
        IEnumerable<TSource> source,
        Func<TSource, string> keySelector)
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(Collation));
        return source.OrderBy(keySelector, _comparer);
    }

    /// <summary>Releases a host ICU collation. The shared ordinal value remains usable.</summary>
    public void Dispose()
    {
        if (_shared) return;
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _owned?.Dispose();
    }
}
