using System.Diagnostics.CodeAnalysis;

namespace Trulic.HostTesting;

/// <summary>
/// The host that <see cref="HostCheck"/> compares with a rule. Write one for each host, over the interface that the host
/// has in production: an endpoint, a message handler or a service.
/// </summary>
/// <typeparam name="TState">The generated type whose value the rule moves.</typeparam>
/// <typeparam name="TStep">What a case runs: a generated command, a fact, or a type of the test that also holds the time.</typeparam>
public interface IHostUnderTest<TState, TStep>
    where TState : notnull
    where TStep : notnull
{
    /// <summary>Puts the host at <paramref name="start"/>, with no events. The check runs it before each case.</summary>
    Task ResetAsync(TState start);

    /// <summary>Runs <paramref name="step"/> and gives the answer of the host. Return when the host has saved the result and
    /// its events, because the check reads them next.</summary>
    [SuppressMessage("Naming", "CA1716", Justification = "The word is reserved only in Visual Basic.")]
    Task<HostAnswer> RunStepAsync(TStep step);

    /// <summary>Reads what the host has saved now, from its storage and not from the answer to a step.</summary>
    Task<HostObservation<TState>> ObserveAsync();
}
