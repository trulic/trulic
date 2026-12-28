using Trulic.Runtime;

namespace Trulic.HostTesting;

/// <summary>
/// Runs the same steps against a Trulic rule and the code that hosts it:
/// <code>await HostCheck.RunAsync(host, (order, command) => OrderTransitions.Apply(order, command), [
///     new("underpayment", draft, [new Order.Command.Pay(tooLittle), new Order.Command.Ship()]),
/// ]);</code>
/// <para>
/// Each case starts the rule and the host at the same state. After each step the check compares the answer, the saved state
/// and the events. A case stops at its first difference, because the host then runs from another state than the rule.
/// </para>
/// </summary>
/// <remarks>Each overload takes one result type of a generated <c>Apply</c>. It returns a report when every case agrees, and
/// throws a <see cref="HostCheckException"/> otherwise.</remarks>
public static class HostCheck
{
    /// <summary>Checks a host against a rule that can reject a step.</summary>
    public static Task<HostReport> RunAsync<TState, TStep, TError>(
        IHostUnderTest<TState, TStep> host,
        Func<TState, TStep, Result<TState, TError>> rule,
        IReadOnlyList<HostCase<TState, TStep>> cases)
        where TState : notnull
        where TStep : notnull
    {
        ArgumentNullException.ThrowIfNull(rule);
        return RunAsync(host, cases, (state, step) => rule(state, step).Match(
            next => new RuleOutcome<TState>(next, [], null),
            error => new RuleOutcome<TState>(state, [], error)));
    }

    /// <summary>Checks a host against a rule that can reject a step and emits events.</summary>
    public static Task<HostReport> RunAsync<TState, TStep, TError>(
        IHostUnderTest<TState, TStep> host,
        Func<TState, TStep, Result<DomainOutcome<TState>, TError>> rule,
        IReadOnlyList<HostCase<TState, TStep>> cases)
        where TState : notnull
        where TStep : notnull
    {
        ArgumentNullException.ThrowIfNull(rule);
        return RunAsync(host, cases, (state, step) => rule(state, step).Match(
            outcome => new RuleOutcome<TState>(outcome.Result, outcome.Intents, null),
            error => new RuleOutcome<TState>(state, [], error)));
    }

    /// <summary>Checks a host against a rule that accepts each step.</summary>
    public static Task<HostReport> RunAsync<TState, TStep>(
        IHostUnderTest<TState, TStep> host,
        Func<TState, TStep, TState> rule,
        IReadOnlyList<HostCase<TState, TStep>> cases)
        where TState : notnull
        where TStep : notnull
    {
        ArgumentNullException.ThrowIfNull(rule);
        return RunAsync(host, cases, (state, step) => new RuleOutcome<TState>(rule(state, step), [], null));
    }

    /// <summary>Checks a host against a rule that accepts each step and emits events.</summary>
    public static Task<HostReport> RunAsync<TState, TStep>(
        IHostUnderTest<TState, TStep> host,
        Func<TState, TStep, DomainOutcome<TState>> rule,
        IReadOnlyList<HostCase<TState, TStep>> cases)
        where TState : notnull
        where TStep : notnull
    {
        ArgumentNullException.ThrowIfNull(rule);
        return RunAsync(host, cases, (state, step) =>
        {
            var outcome = rule(state, step);
            return new RuleOutcome<TState>(outcome.Result, outcome.Intents, null);
        });
    }

    private static Task<HostReport> RunAsync<TState, TStep>(
        IHostUnderTest<TState, TStep> host,
        IReadOnlyList<HostCase<TState, TStep>> cases,
        Func<TState, TStep, RuleOutcome<TState>> rule)
        where TState : notnull
        where TStep : notnull
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(cases);
        if (cases.Count == 0)
            throw new ArgumentException("A check needs a case.", nameof(cases));
        return new CheckRun<TState, TStep>(host, rule).RunAsync(cases);
    }
}

/// <param name="State">The state after the step, which a rejection keeps.</param>
internal readonly record struct RuleOutcome<TState>(TState State, IReadOnlyList<object> Events, object? Rejection);
