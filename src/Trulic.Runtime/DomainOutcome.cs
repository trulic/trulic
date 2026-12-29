using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Trulic.Runtime;

/// <summary>
/// Host-facing return shape for any Trulic function that produces
/// side-outputs (today: <c>emits</c>; later: <c>request</c>,
/// <c>schedule</c>, <c>compensate</c>). Pairs the function's primary
/// result with a flat bag of intents that the host commits atomically
/// alongside the result (outbox pattern).
/// <para>
/// The flat bag is intentional: adding a new intent kind only requires
/// a new <see cref="IDomainIntent"/>-derived marker, never a new field
/// here, so callers written today stay source-compatible as the
/// intent taxonomy grows.
/// </para>
/// </summary>
/// <typeparam name="T">The function's declared return type.</typeparam>
public sealed record DomainOutcome<T>(T Result, IReadOnlyList<IDomainIntent> Intents) : IDomainOutcome
{
    object? IDomainOutcome.Result => Result;

    private readonly IReadOnlyList<IDomainIntent> _intents = Snapshot(Intents);

    /// <summary>
    /// The intents the function produced, in commit order. The bag is
    /// SNAPSHOTTED at construction and handed out read-only, so the caller
    /// that built the list cannot add to an outcome afterwards and the
    /// receiver cannot cast the property back to the list it was given
    /// (`README.md`, "a value never changes after it exists").
    /// </summary>
    /// <exception cref="ArgumentNullException">The bag is null.</exception>
    /// <exception cref="ArgumentException">The bag contains a null entry.</exception>
    public IReadOnlyList<IDomainIntent> Intents
    {
        get => _intents;
        init => _intents = Snapshot(value);
    }

    // Events filters by type, so a null entry kept here would be an event the
    // host never sees. Result may be null: a keyed fact group returns it for a
    // permitted absence.
    private static ReadOnlyCollection<IDomainIntent> Snapshot(IReadOnlyList<IDomainIntent> Intents)
    {
        if (Intents is null) throw new ArgumentNullException(nameof(Intents));
        var copy = Intents.ToArray();
        for (var i = 0; i < copy.Length; i++)
        {
            if (copy[i] is null)
                throw new ArgumentException(
                    $"Intent at index {i} is null; DomainOutcome intents must be non-null.", nameof(Intents));
        }
        return new ReadOnlyCollection<IDomainIntent>(copy);
    }

    /// <summary>
    /// Typed view over the subset of <see cref="Intents"/> that are
    /// events. Equivalent to <c>Intents.OfType&lt;IDomainEvent&gt;()</c>;
    /// provided for ergonomic filtering at the call site.
    /// </summary>
    public IEnumerable<IDomainEvent> Events => Intents.OfType<IDomainEvent>();

    /// <summary>
    /// Content equality over <see cref="Result"/> and the ordered
    /// <see cref="Intents"/> sequence. The compiler-generated record equality
    /// compares <see cref="Intents"/> by reference (an <c>IReadOnlyList</c>
    /// field), so two outcomes with identical result and intent contents would
    /// otherwise compare unequal — inconsistent with every other runtime type.
    /// Order-sensitive: the intent bag is committed in order (outbox pattern).
    /// </summary>
    public bool Equals(DomainOutcome<T>? other) =>
        other is not null
        && EqualityComparer<T>.Default.Equals(Result, other.Result)
        && Intents.SequenceEqual(other.Intents);

    public override int GetHashCode()
    {
        var hash = 17;
        hash = (hash * 31) + (Result is null ? 0 : EqualityComparer<T>.Default.GetHashCode(Result));
        foreach (var intent in Intents)
            hash = (hash * 31) + intent.GetHashCode();
        return hash;
    }
}

/// <summary>The returned value of a <see cref="DomainOutcome{T}"/>, whatever its type argument.</summary>
internal interface IDomainOutcome
{
    IEnumerable<IDomainEvent> Events { get; }
    object? Result { get; }
}
