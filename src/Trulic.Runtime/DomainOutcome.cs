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
}
