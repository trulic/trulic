namespace Trulic.HostTesting;

/// <summary>What a host has saved after a step: its state and every event since <c>ResetAsync</c>, in order.</summary>
public sealed class HostObservation<TState>
    where TState : notnull
{
    /// <summary>An observation of a host that stores a whole <typeparamref name="TState"/>.</summary>
    /// <param name="state">The saved value, or null when the host has none.</param>
    /// <param name="events">The events since the reset, or <see cref="HostEvents.NotExposed"/>.</param>
    public HostObservation(TState? state, IEnumerable<object> events)
        : this(HostState<TState>.Whole(state), events)
    {
    }

    /// <summary>An observation of a host that exposes a part of its state.</summary>
    /// <param name="state">Each field, with its value or without one.</param>
    /// <param name="events">The events since the reset, or <see cref="HostEvents.NotExposed"/>.</param>
    public HostObservation(HostState<TState> state, IEnumerable<object> events)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(events);
        State = state;
        Events = ReferenceEquals(events, HostEvents.NotExposed) ? null : [.. events];
        if (Events?.Contains(null!) == true)
            throw new ArgumentException("An event is null.", nameof(events));
    }

    internal HostState<TState> State { get; }

    internal bool ExposesState => State.Readings.Any(reading => reading.Exposure != Exposure.None);

    internal IReadOnlyList<object>? Events { get; }
}

/// <summary>The events of a host that does not show them.</summary>
public static class HostEvents
{
    /// <summary>The host does not expose its events, and the author accepts that no step compares them. The report names
    /// this gap. A host that exposes events and has none gives an empty list.</summary>
    public static IEnumerable<object> NotExposed { get; } = new List<object>();
}
