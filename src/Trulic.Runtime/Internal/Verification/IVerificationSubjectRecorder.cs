using System.ComponentModel;

namespace Trulic.Runtime.Internal.Verification;

/// <summary>
/// A run context that records where a verify row's subject ran (review B6):
/// which of the row's calls the subject made, as opposed to the calls its
/// input and expected sides make. Coverage credits a function only with what
/// the subject ran, so it reads the span from the run instead of inferring it
/// from names. A context that does not implement it records no span, and its
/// row's calls credit nothing beyond the row's own function.
/// <para>
/// A separate interface, not members of <see cref="IVerificationRunContext"/>:
/// the runtime targets netstandard2.0, which has no default interface members,
/// so a new member would break every context a host or a test implements.
/// </para>
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVerificationSubjectRecorder
{
    /// <summary>
    /// The row's subject is about to run. <paramref name="function"/> names
    /// the function a function row calls (<c>Module.Function</c>); null for a
    /// transition row, whose subject is the transition the row calls. The
    /// function row prepares its inputs first. A transition row can still evaluate inputs here.
    /// </summary>
    void BeginSubject(string? function);

    /// <summary>The row's subject returned; what follows is the row's
    /// expected side and its comparison.</summary>
    void EndSubject();

    /// <summary>
    /// A transition's body, or a <c>Replay</c> of a block's commands or facts,
    /// begins. <paramref name="pins"/> is true for a <c>Replay</c>: the
    /// transitions it runs are its own, not subjects of their own.
    /// </summary>
    void TransitionBegins(bool pins);
}

/// <summary>Observes the value that enters an alias check. The check call itself has no arguments.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVerificationAliasRecorder
{
    void AliasInput(object? value);
    void AliasOutcome(object? value, string? rejection);
}
