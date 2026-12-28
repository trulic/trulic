namespace Trulic.HostTesting;

/// <summary>Steps that run in order from one start, on the rule and on the host.</summary>
/// <param name="name">What the case shows. The report prints it.</param>
/// <param name="start">A state in which the <c>transitions</c> block starts. Reach a later state with steps.</param>
/// <param name="steps">The steps. Include some that the rule rejects.</param>
public sealed class HostCase<TState, TStep>(string name, TState start, IReadOnlyList<TStep> steps)
    where TState : notnull
    where TStep : notnull
{
    internal string Name { get; } = name ?? throw new ArgumentNullException(nameof(name));

    internal TState Start { get; } = start ?? throw new ArgumentNullException(nameof(start));

    internal IReadOnlyList<TStep> Steps { get; } =
        steps is not { Count: > 0 } ? throw new ArgumentException($"The case '{name}' has no steps.", nameof(steps))
        : steps.Contains(default) && default(TStep) is null ? throw new ArgumentException($"A step of '{name}' is null.", nameof(steps))
        : [.. steps];
}
