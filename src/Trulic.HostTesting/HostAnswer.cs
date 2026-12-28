namespace Trulic.HostTesting;

/// <summary>What the host answered to one step.</summary>
public sealed class HostAnswer
{
    private HostAnswer(AnswerKind kind, object? rejection = null, string? name = null)
    {
        Kind = kind;
        Rejection = rejection;
        Name = name;
    }

    /// <summary>The host accepted the step.</summary>
    public static HostAnswer Accepted { get; } = new(AnswerKind.Accepted);

    /// <summary>The host does not tell whether it accepted the step. The report names this gap.</summary>
    public static HostAnswer NotExposed { get; } = new(AnswerKind.NotExposed);

    internal AnswerKind Kind { get; }

    internal object? Rejection { get; }

    internal string? Name { get; }

    /// <summary>The host rejected the step and does not tell why. The report names this gap.</summary>
    public static HostAnswer Rejected() => new(AnswerKind.Rejected);

    /// <summary>The host rejected the step and gives only the name of the rejection: <c>NotAllowed</c>, or a case of the
    /// error. The report says that no details were compared.</summary>
    public static HostAnswer Rejected(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return new HostAnswer(AnswerKind.Rejected, name: name);
    }

    /// <summary>The host rejected the step with <paramref name="rejection"/>, a value of the error of the rule or the whole
    /// <see cref="Runtime.TransitionRejection{TState, TError}"/>. The check compares each field.</summary>
    public static HostAnswer Rejected(object rejection)
    {
        ArgumentNullException.ThrowIfNull(rejection);
        return new HostAnswer(AnswerKind.Rejected, rejection);
    }
}

internal enum AnswerKind
{
    Accepted,
    Rejected,
    NotExposed,
}
