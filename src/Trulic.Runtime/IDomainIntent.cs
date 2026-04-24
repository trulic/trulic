namespace Trulic.Runtime;

/// <summary>
/// Marker for any side-output of a Trulic function — the canonical bag
/// type carried by <see cref="DomainOutcome{T}"/>. New intent kinds
/// (request, schedule, compensate, data request) extend this hierarchy
/// with their own marker so adding a kind never changes the
/// <see cref="DomainOutcome{T}"/> signature.
/// </summary>
public interface IDomainIntent
{
}

/// <summary>
/// Marker implemented by every generated event union that appears in an
/// <c>emits</c> clause. Lets hosts filter the flat
/// <see cref="DomainOutcome{T}.Intents"/> bag via
/// <see cref="DomainOutcome{T}.Events"/> or
/// <c>Intents.OfType&lt;IDomainEvent&gt;()</c>.
/// </summary>
public interface IDomainEvent : IDomainIntent
{
}
