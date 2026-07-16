using System.Collections.Generic;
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
public sealed record DomainOutcome<T>(T Result, IReadOnlyList<IDomainIntent> Intents)
{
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
        && IntentsEqual(Intents, other.Intents);

    // Intents is declared non-nullable, but a record ctor does not validate,
    // and reflection/deserialization can smuggle a null in — equality and
    // hashing must not NRE on it. Null and empty are deliberately distinct.
    private static bool IntentsEqual(
        IReadOnlyList<IDomainIntent>? a, IReadOnlyList<IDomainIntent>? b) =>
        a is null || b is null ? ReferenceEquals(a, b) : a.SequenceEqual(b);

    public override int GetHashCode()
    {
        var hash = 17;
        hash = (hash * 31) + (Result is null ? 0 : EqualityComparer<T>.Default.GetHashCode(Result));
        if (Intents is not null)
        {
            foreach (var intent in Intents)
                hash = (hash * 31) + (intent?.GetHashCode() ?? 0);
        }
        return hash;
    }
}
