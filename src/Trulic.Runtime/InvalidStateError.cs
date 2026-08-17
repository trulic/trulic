namespace Trulic.Runtime;

/// <summary>
/// The error a transition returns when it is applied from a state it has no
/// arrow for (an invalid state transition). It is the typed error channel for
/// transition blocks that declare no domain rejection of their own: a
/// transition that can only fail by being invoked in the wrong state returns
/// <c>Result&lt;Shape, InvalidStateError&gt;</c> (#415). Transitions whose
/// arrows <c>reject</c> a domain error union instead return that union, into
/// which an <c>InvalidState</c> variant is injected — so either way the
/// invalid-state case is a typed, matchable variant named <c>InvalidState</c>,
/// never a stringly-typed sentinel.
/// </summary>
public abstract record InvalidStateError : IBuiltInVariant
{
    private InvalidStateError() { }

    /// <summary>
    /// Backing records for each variant. Nested so the public surface — the
    /// <see cref="InvalidState"/> factory and <c>match</c> patterns — uses the
    /// declared variant name, matching the generated union/error layout (#402).
    /// </summary>
    public static class Variants
    {
        public sealed record InvalidState() : InvalidStateError;
    }

    /// <summary>The transition was applied from a state it has no arrow for.</summary>
    public static InvalidStateError InvalidState { get; } = new Variants.InvalidState();
}
